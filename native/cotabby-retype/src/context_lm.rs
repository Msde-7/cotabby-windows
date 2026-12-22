//! Pure-Rust inference engine for compact int8-quantized BPE Subword Contextual GRU LMs.
//! Loads `models/ctx_lm_{en,he}.npz` directly.

use rustc_hash::FxHashMap;
use std::cell::RefCell;
use std::io;
use std::path::Path;

use crate::npy::load_npz;

const BOS_IDX: usize = 1;
const UNK_IDX: usize = 3;

#[inline]
fn sigmoid(x: f32) -> f32 {
    1.0 / (1.0 + (-x.clamp(-30.0, 30.0)).exp())
}

fn dequantize_rows(q: &[i8], scale: &[f32], cols: usize) -> Vec<f32> {
    let rows = scale.len();
    let mut out = vec![0.0f32; rows * cols];
    for r in 0..rows {
        let s = scale[r];
        let qrow = &q[r * cols..(r + 1) * cols];
        let orow = &mut out[r * cols..(r + 1) * cols];
        for c in 0..cols {
            orow[c] = (qrow[c] as f32) * s;
        }
    }
    out
}

pub fn normalize_text_for_lm(text: &str, lang: &str) -> String {
    let cleaned: String = if lang == "he" {
        text.chars()
            .filter(|&c| {
                !matches!(c, '\u{0591}'..='\u{05c7}' | '\u{200b}'..='\u{200f}' | '\u{feff}')
            })
            .collect()
    } else {
        text.to_lowercase()
    };
    cleaned.split_whitespace().collect::<Vec<_>>().join(" ")
}

pub struct BpeTokenizer {
    token_to_id: FxHashMap<String, usize>,
    merge_ranks: FxHashMap<(String, String), usize>,
    cache: RefCell<FxHashMap<String, Vec<usize>>>,
}

impl BpeTokenizer {
    pub fn new(vocab: &[String], merges: &[String]) -> Self {
        let mut token_to_id = FxHashMap::with_capacity_and_hasher(vocab.len(), Default::default());
        for (i, tok) in vocab.iter().enumerate() {
            token_to_id.insert(tok.clone(), i);
        }
        let mut merge_ranks = FxHashMap::with_capacity_and_hasher(merges.len(), Default::default());
        for (rank, m) in merges.iter().enumerate() {
            if let Some((a, b)) = m.split_once(' ') {
                merge_ranks.insert((a.to_string(), b.to_string()), rank);
            }
        }
        Self {
            token_to_id,
            merge_ranks,
            cache: RefCell::new(FxHashMap::default()),
        }
    }

    fn encode_piece(&self, piece: &str) -> Vec<usize> {
        if piece.is_empty() {
            return Vec::new();
        }
        if let Some(cached) = self.cache.borrow().get(piece) {
            return cached.clone();
        }
        let ids = if let Some(&tok) = self.token_to_id.get(piece) {
            vec![tok]
        } else {
            let mut symbols: Vec<String> = piece.chars().map(|c| c.to_string()).collect();
            while symbols.len() > 1 {
                let mut best_rank = usize::MAX;
                let mut best_pair: Option<(String, String)> = None;
                for i in 0..symbols.len() - 1 {
                    let pair = (symbols[i].clone(), symbols[i + 1].clone());
                    if let Some(&r) = self.merge_ranks.get(&pair) {
                        if r < best_rank {
                            best_rank = r;
                            best_pair = Some(pair);
                        }
                    }
                }
                let Some((a, b)) = best_pair else { break };
                let merged = format!("{a}{b}");
                let mut out = Vec::with_capacity(symbols.len());
                let mut i = 0;
                while i < symbols.len() {
                    if i + 1 < symbols.len() && symbols[i] == a && symbols[i + 1] == b {
                        out.push(merged.clone());
                        i += 2;
                    } else {
                        out.push(symbols[i].clone());
                        i += 1;
                    }
                }
                symbols = out;
            }
            symbols
                .iter()
                .map(|s| *self.token_to_id.get(s).unwrap_or(&UNK_IDX))
                .collect()
        };

        let mut cache = self.cache.borrow_mut();
        if cache.len() >= 16_384 {
            cache.clear();
        }
        cache.insert(piece.to_string(), ids.clone());
        ids
    }

    pub fn encode_word(&self, word: &str) -> Vec<usize> {
        if word.is_empty() {
            return Vec::new();
        }
        let piece = format!("\u{2581}{word}");
        self.encode_piece(&piece)
    }

    pub fn encode_words(&self, words: &[String]) -> Vec<usize> {
        let mut out = Vec::new();
        for w in words {
            if !w.is_empty() {
                out.extend(self.encode_word(w));
            }
        }
        out
    }
}

pub struct ContextGRULM {
    pub lang: &'static str,
    bpe: BpeTokenizer,
    vocab_size: usize,
    emb_dim: usize,
    h1_dim: usize,
    h2_dim: usize,
    /// (V, D)
    emb: Vec<f32>,
    /// (3H1, D)
    w1_ih: Vec<f32>,
    /// (3H1, H1)
    w1_hh: Vec<f32>,
    b1_ih: Vec<f32>,
    b1_hh: Vec<f32>,
    /// (3H2, H1)
    w2_ih: Vec<f32>,
    /// (3H2, H2)
    w2_hh: Vec<f32>,
    b2_ih: Vec<f32>,
    b2_hh: Vec<f32>,
    ln_w: Vec<f32>,
    ln_b: Vec<f32>,
    head_b: Vec<f32>,
}

impl ContextGRULM {
    pub fn load(npz_path: &Path, lang: &'static str) -> io::Result<Self> {
        let d = load_npz(npz_path)?;
        let bpe = BpeTokenizer::new(d["vocab"].as_str()?, d["merges"].as_str()?);
        let emb_shape = &d["emb_q"].shape;
        let vocab_size = emb_shape[0];
        let emb_dim = emb_shape[1];
        let h1_dim = d["g1_hh_q"].shape[1];
        let h2_dim = d["g2_hh_q"].shape[1];

        Ok(Self {
            lang,
            bpe,
            vocab_size,
            emb_dim,
            h1_dim,
            h2_dim,
            emb: dequantize_rows(d["emb_q"].as_i8()?, d["emb_s"].as_f32()?, emb_dim),
            w1_ih: dequantize_rows(d["g1_ih_q"].as_i8()?, d["g1_ih_s"].as_f32()?, emb_dim),
            w1_hh: dequantize_rows(d["g1_hh_q"].as_i8()?, d["g1_hh_s"].as_f32()?, h1_dim),
            b1_ih: d["g1_bih"].as_f32()?.to_vec(),
            b1_hh: d["g1_bhh"].as_f32()?.to_vec(),
            w2_ih: dequantize_rows(d["g2_ih_q"].as_i8()?, d["g2_ih_s"].as_f32()?, h1_dim),
            w2_hh: dequantize_rows(d["g2_hh_q"].as_i8()?, d["g2_hh_s"].as_f32()?, h2_dim),
            b2_ih: d["g2_bih"].as_f32()?.to_vec(),
            b2_hh: d["g2_bhh"].as_f32()?.to_vec(),
            ln_w: d["ln_w"].as_f32()?.to_vec(),
            ln_b: d["ln_b"].as_f32()?.to_vec(),
            head_b: d["head_b"].as_f32()?.to_vec(),
        })
    }

    fn step_one(&self, tok_id: usize, h1: &mut [f32], h2: &mut [f32]) {
        let d = self.emb_dim;
        let h1d = self.h1_dim;
        let h2d = self.h2_dim;
        let x = &self.emb[tok_id * d..(tok_id + 1) * d];

        // Layer 1 GRU
        let g1 = 3 * h1d;
        let mut gi1 = vec![0.0f32; g1];
        let mut gh1 = vec![0.0f32; g1];
        for r in 0..g1 {
            let wi = &self.w1_ih[r * d..(r + 1) * d];
            let mut si = self.b1_ih[r];
            for k in 0..d {
                si += wi[k] * x[k];
            }
            gi1[r] = si;

            let wh = &self.w1_hh[r * h1d..(r + 1) * h1d];
            let mut sh = self.b1_hh[r];
            for k in 0..h1d {
                sh += wh[k] * h1[k];
            }
            gh1[r] = sh;
        }
        for j in 0..h1d {
            let r = sigmoid(gi1[j] + gh1[j]);
            let z = sigmoid(gi1[h1d + j] + gh1[h1d + j]);
            let n = (gi1[2 * h1d + j] + r * gh1[2 * h1d + j]).tanh();
            h1[j] = (1.0 - z) * n + z * h1[j];
        }

        // Layer 2 GRU
        let g2 = 3 * h2d;
        let mut gi2 = vec![0.0f32; g2];
        let mut gh2 = vec![0.0f32; g2];
        for r in 0..g2 {
            let wi = &self.w2_ih[r * h1d..(r + 1) * h1d];
            let mut si = self.b2_ih[r];
            for k in 0..h1d {
                si += wi[k] * h1[k];
            }
            gi2[r] = si;

            let wh = &self.w2_hh[r * h2d..(r + 1) * h2d];
            let mut sh = self.b2_hh[r];
            for k in 0..h2d {
                sh += wh[k] * h2[k];
            }
            gh2[r] = sh;
        }
        for j in 0..h2d {
            let r = sigmoid(gi2[j] + gh2[j]);
            let z = sigmoid(gi2[h2d + j] + gh2[h2d + j]);
            let n = (gi2[2 * h2d + j] + r * gh2[2 * h2d + j]).tanh();
            h2[j] = (1.0 - z) * n + z * h2[j];
        }
    }

    fn log_probs_from_h2(&self, h2: &[f32]) -> Vec<f32> {
        let d = self.h2_dim;
        let mean: f32 = h2.iter().sum::<f32>() / (d as f32);
        let var: f32 = h2.iter().map(|&v| (v - mean) * (v - mean)).sum::<f32>() / (d as f32);
        let inv_std = 1.0 / (var + 1e-5).sqrt();
        let mut normed = vec![0.0f32; d];
        for i in 0..d {
            normed[i] = (h2[i] - mean) * inv_std * self.ln_w[i] + self.ln_b[i];
        }
        let mut logits = vec![0.0f32; self.vocab_size];
        let mut max_l = f32::NEG_INFINITY;
        for v in 0..self.vocab_size {
            let erow = &self.emb[v * d..(v + 1) * d];
            let mut s = self.head_b[v];
            for k in 0..d {
                s += erow[k] * normed[k];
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
        let log_z = max_l + sum_exp.ln();
        for l in &mut logits {
            *l -= log_z;
        }
        logits
    }

    pub fn score_candidates(
        &self,
        prev_words: &[String],
        candidates: &[String],
        next_words: &[String],
    ) -> Vec<f32> {
        if candidates.is_empty() {
            return Vec::new();
        }
        let norm_prev: Vec<String> = prev_words
            .iter()
            .map(|w| normalize_text_for_lm(w, self.lang))
            .filter(|w| !w.is_empty())
            .collect();
        let start = norm_prev.len().saturating_sub(6);
        let mut prefix_ids = vec![BOS_IDX];
        prefix_ids.extend(self.bpe.encode_words(&norm_prev[start..]));

        let mut base_h1 = vec![0.0f32; self.h1_dim];
        let mut base_h2 = vec![0.0f32; self.h2_dim];
        for &tid in &prefix_ids {
            self.step_one(tid, &mut base_h1, &mut base_h2);
        }
        let first_lp = self.log_probs_from_h2(&base_h2);

        let norm_next: Vec<String> = next_words
            .iter()
            .map(|w| normalize_text_for_lm(w, self.lang))
            .filter(|w| !w.is_empty())
            .collect();
        let next_ids = self.bpe.encode_words(&norm_next);

        let mut scores = Vec::with_capacity(candidates.len());
        for cand in candidates {
            let nc = normalize_text_for_lm(cand, self.lang);
            let mut seq = if nc.is_empty() {
                vec![UNK_IDX]
            } else {
                let s = self.bpe.encode_word(&nc);
                if s.is_empty() { vec![UNK_IDX] } else { s }
            };
            seq.extend_from_slice(&next_ids);

            let mut total = first_lp[seq[0]];
            if seq.len() > 1 {
                let mut h1 = base_h1.clone();
                let mut h2 = base_h2.clone();
                for t in 0..seq.len() - 1 {
                    self.step_one(seq[t], &mut h1, &mut h2);
                    let lp = self.log_probs_from_h2(&h2);
                    total += lp[seq[t + 1]];
                }
            }
            scores.push(total);
        }
        scores
    }
}
