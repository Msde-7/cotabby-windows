//! Pure-Rust inference engine for trained PyTorch Character-level GRU Language Models.
//! Loads `models/char_lm_{en,he}.npz` directly with zero Python/BLAS overhead.

use rustc_hash::FxHashMap;
use std::cell::RefCell;
use std::io;
use std::path::Path;

use crate::npy::load_npz;

const BOS_IDX: usize = 1;
const EOS_IDX: usize = 2;
const UNK_IDX: usize = 3;
const CACHE_CAP: usize = 8192;

#[inline]
fn sigmoid(x: f32) -> f32 {
    1.0 / (1.0 + (-x.clamp(-30.0, 30.0)).exp())
}

pub struct NeuralCharLM {
    char_to_idx: FxHashMap<char, usize>,
    vocab_size: usize,
    emb_dim: usize,
    hidden_dim: usize,
    /// (V, D)
    emb: Vec<f32>,
    /// (3H, D) row-major (PyTorch layout: each row is dot-producted with x!)
    w_ih: Vec<f32>,
    /// (3H, H) row-major
    w_hh: Vec<f32>,
    /// (3H,)
    b_ih: Vec<f32>,
    /// (3H,)
    b_hh: Vec<f32>,
    /// (V, H) row-major
    head_w: Vec<f32>,
    /// (V,)
    head_b: Vec<f32>,
    score_cache: RefCell<FxHashMap<String, f32>>,
    prefix_cache: RefCell<FxHashMap<String, f32>>,
}

impl NeuralCharLM {
    pub fn load(npz_path: &Path) -> io::Result<Self> {
        let arrays = load_npz(npz_path)?;
        let vocab = arrays
            .get("vocab")
            .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing vocab"))?
            .as_str()?;

        let mut char_to_idx = FxHashMap::default();
        for (i, tok) in vocab.iter().enumerate() {
            let mut chars = tok.chars();
            if let (Some(ch), None) = (chars.next(), chars.next()) {
                char_to_idx.insert(ch, i);
            }
        }

        let emb_arr = arrays.get("emb_weight").ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing emb_weight"))?;
        let vocab_size = emb_arr.shape[0];
        let emb_dim = emb_arr.shape[1];
        let w_hh_arr = arrays.get("gru_weight_hh").ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing gru_weight_hh"))?;
        let hidden_dim = w_hh_arr.shape[1];

        Ok(Self {
            char_to_idx,
            vocab_size,
            emb_dim,
            hidden_dim,
            emb: emb_arr.as_f32()?.to_vec(),
            w_ih: arrays["gru_weight_ih"].as_f32()?.to_vec(),
            w_hh: w_hh_arr.as_f32()?.to_vec(),
            b_ih: arrays["gru_bias_ih"].as_f32()?.to_vec(),
            b_hh: arrays["gru_bias_hh"].as_f32()?.to_vec(),
            head_w: arrays["head_weight"].as_f32()?.to_vec(),
            head_b: arrays["head_bias"].as_f32()?.to_vec(),
            score_cache: RefCell::new(FxHashMap::default()),
            prefix_cache: RefCell::new(FxHashMap::default()),
        })
    }

    fn run_sequence(&self, ids: &[usize]) -> f32 {
        let h_dim = self.hidden_dim;
        let d_dim = self.emb_dim;
        let v_dim = self.vocab_size;
        let g3 = 3 * h_dim;

        let mut h = vec![0.0f32; h_dim];
        let mut gi = vec![0.0f32; g3];
        let mut gh = vec![0.0f32; g3];
        let mut logits = vec![0.0f32; v_dim];
        let mut total_logp = 0.0f64;

        let steps = ids.len() - 1;
        for t in 0..steps {
            let in_id = ids[t];
            let target_id = ids[t + 1];
            let x = &self.emb[in_id * d_dim..(in_id + 1) * d_dim];

            // gi = W_ih * x + b_ih, gh = W_hh * h + b_hh
            for row in 0..g3 {
                let wi = &self.w_ih[row * d_dim..(row + 1) * d_dim];
                let mut sum_i = self.b_ih[row];
                for k in 0..d_dim {
                    sum_i += wi[k] * x[k];
                }
                gi[row] = sum_i;

                let wh = &self.w_hh[row * h_dim..(row + 1) * h_dim];
                let mut sum_h = self.b_hh[row];
                for k in 0..h_dim {
                    sum_h += wh[k] * h[k];
                }
                gh[row] = sum_h;
            }

            // GRU update
            for j in 0..h_dim {
                let r = sigmoid(gi[j] + gh[j]);
                let z = sigmoid(gi[h_dim + j] + gh[h_dim + j]);
                let n = (gi[2 * h_dim + j] + r * gh[2 * h_dim + j]).tanh();
                h[j] = (1.0 - z) * n + z * h[j];
            }

            // Output logits + log-softmax at target_id
            let mut max_l = f32::NEG_INFINITY;
            for v in 0..v_dim {
                let hw = &self.head_w[v * h_dim..(v + 1) * h_dim];
                let mut s = self.head_b[v];
                for k in 0..h_dim {
                    s += hw[k] * h[k];
                }
                logits[v] = s;
                if s > max_l {
                    max_l = s;
                }
            }
            let mut sum_exp = 0.0f32;
            for &l in &logits {
                sum_exp += (l - max_l).exp();
            }
            let logp = (logits[target_id] - max_l) - sum_exp.ln();
            total_logp += logp as f64;
        }
        (total_logp / steps as f64) as f32
    }

    pub fn mean_log_prob(&self, text: &str) -> f32 {
        if text.is_empty() {
            return -20.0;
        }
        if let Some(&v) = self.score_cache.borrow().get(text) {
            return v;
        }
        let mut ids = Vec::with_capacity(text.chars().count() + 2);
        ids.push(BOS_IDX);
        for ch in text.chars() {
            ids.push(*self.char_to_idx.get(&ch).unwrap_or(&UNK_IDX));
        }
        ids.push(EOS_IDX);
        let score = self.run_sequence(&ids);
        let mut cache = self.score_cache.borrow_mut();
        if cache.len() >= CACHE_CAP {
            cache.clear();
        }
        cache.insert(text.to_string(), score);
        score
    }

    pub fn prefix_mean_log_prob(&self, text: &str) -> f32 {
        if text.is_empty() {
            return -20.0;
        }
        if let Some(&v) = self.prefix_cache.borrow().get(text) {
            return v;
        }
        let mut ids = Vec::with_capacity(text.chars().count() + 1);
        ids.push(BOS_IDX);
        for ch in text.chars() {
            ids.push(*self.char_to_idx.get(&ch).unwrap_or(&UNK_IDX));
        }
        let score = self.run_sequence(&ids);
        let mut cache = self.prefix_cache.borrow_mut();
        if cache.len() >= CACHE_CAP {
            cache.clear();
        }
        cache.insert(text.to_string(), score);
        score
    }
}
