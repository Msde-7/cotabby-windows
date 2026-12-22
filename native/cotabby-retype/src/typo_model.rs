//! Learned Neural Noisy-Channel Typo Scorer & Zero-FP Abstention Gate (pure Rust).

use rustc_hash::FxHashMap;
use std::io;
use std::path::Path;

use crate::keyboard_align::{keyboard_align, AlignResult, SkipBigramIndex};
use crate::keycodes::Layout;
use crate::neural_lm::NeuralCharLM;
use crate::npy::load_npz;
use crate::wordfreq::WordFreqTable;

const EN_MORPH_PREFIXES: &[&str] = &[
    "un", "re", "pre", "non", "sub", "anti", "auto", "semi", "over", "under", "out", "mis", "dis",
    "inter", "super", "trans", "hyper", "micro", "macro", "multi", "meta", "cyber", "tele",
    "pseudo", "proto", "counter",
];

const EN_MORPH_SUFFIXES: &[&str] = &[
    "ness", "less", "able", "ible", "ment", "tion", "sion", "ship", "hood", "like", "wise", "ward",
    "fold", "full", "ish", "ify", "ize", "ise", "ing", "ers", "est", "ist", "ism", "ity", "ous",
    "ive", "ful", "ly", "ed", "er", "es",
];

const HE_PROCLITICS: &[&str] = &[
    "וה", "וב", "ול", "וכ", "ומ", "וש", "שב", "של", "שמ", "שכ", "שה", "כש", "לכ", "ו", "ה", "ב",
    "ל", "כ", "מ", "ש",
];

const EN_TECH_SUFFIXES: &[&str] = &[
    "db", "js", "ts", "py", "sql", "api", "cli", "sdk", "gpu", "cpu", "llm", "mcp", "ui", "os",
    "io",
];

const EN_US_UK_SUFFIX_TWINS: &[(&str, &str)] = &[
    ("ization", "isation"),
    ("izations", "isations"),
    ("ize", "ise"),
    ("ized", "ised"),
    ("izes", "ises"),
    ("izing", "ising"),
    ("izer", "iser"),
    ("izers", "isers"),
    ("izable", "isable"),
    ("yze", "yse"),
    ("yzed", "ysed"),
    ("yzes", "yses"),
    ("yzing", "ysing"),
];

pub fn is_us_uk_spelling_twin(a: &str, b: &str) -> bool {
    if !a.is_ascii() || !b.is_ascii() || a.len() != b.len() {
        return false;
    }
    for &(us_suf, uk_suf) in EN_US_UK_SUFFIX_TWINS {
        let ls = us_suf.len();
        if a.len() >= ls + 4 && a[..a.len() - ls] == b[..b.len() - ls] {
            if (a.ends_with(us_suf) && b.ends_with(uk_suf))
                || (a.ends_with(uk_suf) && b.ends_with(us_suf))
            {
                return true;
            }
        }
    }
    false
}

pub fn best_missing_space_split(
    word: &str,
    word_to_zipf: &FxHashMap<String, f32>,
) -> (f32, String, String) {
    let chars: Vec<char> = word.chars().collect();
    let n = chars.len();
    if n < 4 {
        return (0.0, String::new(), String::new());
    }
    let mut best_z = 0.0f32;
    let mut best_a = String::new();
    let mut best_b = String::new();
    for k in 2..n - 1 {
        let a: String = chars[..k].iter().collect();
        let za = word_to_zipf.get(&a).copied().unwrap_or(0.0);
        if za <= best_z || (k == 2 && za < 4.6) {
            continue;
        }
        let b: String = chars[k..].iter().collect();
        let zb = word_to_zipf.get(&b).copied().unwrap_or(0.0);
        if (n - k) == 2 && zb < 4.6 {
            continue;
        }
        let m = za.min(zb);
        if m > best_z {
            best_z = m;
            best_a = a;
            best_b = b;
        }
    }
    (best_z, best_a, best_b)
}

pub fn is_valid_morph_form(
    word: &str,
    layout: Layout,
    word_to_zipf: &FxHashMap<String, f32>,
    skip_code_lead_prefix: bool,
) -> bool {
    let n = word.chars().count();
    match layout {
        Layout::Us => {
            if !skip_code_lead_prefix && (5..=8).contains(&n) {
                if let Some(first) = word.chars().next() {
                    if "acdfgkmpqrsvxeijuz".contains(first) {
                        let rest = &word[first.len_utf8()..];
                        if word_to_zipf.get(rest).copied().unwrap_or(0.0) >= 3.8 {
                            return true;
                        }
                    }
                }
            }
            for &pre in EN_MORPH_PREFIXES {
                if n >= pre.len() + 4 && word.starts_with(pre) {
                    if word_to_zipf.get(&word[pre.len()..]).copied().unwrap_or(0.0) >= 2.6 {
                        return true;
                    }
                }
            }
            for &suf in EN_MORPH_SUFFIXES {
                if n >= suf.len() + 4 && word.ends_with(suf) {
                    let stem = &word[..word.len() - suf.len()];
                    if suf == "ing"
                        && n >= 7
                        && stem.ends_with('e')
                        && stem.len() >= 4
                        && !matches!(stem.as_bytes()[stem.len() - 2], b'a' | b'e' | b'i' | b'o' | b'u' | b'y')
                        && word_to_zipf.get(word).copied().unwrap_or(0.0) == 0.0
                        && word_to_zipf.get(stem).copied().unwrap_or(0.0) >= 3.5
                    {
                        let cand = format!("{}ing", &stem[..stem.len() - 1]);
                        if word_to_zipf.get(&cand).copied().unwrap_or(0.0) >= 3.8 {
                            continue;
                        }
                    }
                    let stem_e = format!("{stem}e");
                    if word_to_zipf.get(stem).copied().unwrap_or(0.0) >= 2.6
                        || word_to_zipf.get(&stem_e).copied().unwrap_or(0.0) >= 2.8
                    {
                        return true;
                    }
                }
            }
            for &ts in EN_TECH_SUFFIXES {
                if n >= ts.len() + 3
                    && word.ends_with(ts)
                    && word_to_zipf.get(&word[..word.len() - ts.len()]).copied().unwrap_or(0.0) >= 2.4
                {
                    return true;
                }
            }
        }
        Layout::Il => {
            for &pre in HE_PROCLITICS {
                let lp = pre.chars().count();
                if n >= lp + 3 && word.starts_with(pre) {
                    let rest = &word[pre.len()..];
                    if pre == "מ" && n >= 5 && rest.starts_with('ב') {
                        let rest2 = &rest['ב'.len_utf8()..];
                        if word_to_zipf.get(rest).copied().unwrap_or(0.0) >= 5.0
                            && word_to_zipf.get(rest2).copied().unwrap_or(0.0) >= 4.5
                        {
                            continue;
                        }
                    }
                    if word_to_zipf.get(rest).copied().unwrap_or(0.0) >= 2.6 {
                        return true;
                    }
                }
            }
        }
    }
    false
}

#[inline]
pub fn rank_score(cand_zipf: f32, al: AlignResult) -> f32 {
    cand_zipf * 0.60 - al.cost * 1.55
}

#[inline]
fn gelu(x: f32) -> f32 {
    0.5 * x * (1.0 + (0.7978845608f32 * (x + 0.044715 * x * x * x)).tanh())
}

#[inline]
fn sigmoid(x: f32) -> f32 {
    if x >= 0.0 {
        1.0 / (1.0 + (-x.min(40.0)).exp())
    } else {
        let z = x.max(-40.0).exp();
        z / (1.0 + z)
    }
}

pub struct NeuralTypoScorer {
    mean: Vec<f32>,
    std: Vec<f32>,
    /// w1: (64, 32)
    w1: Vec<f32>,
    b1: Vec<f32>,
    /// w2: (32, 64)
    w2: Vec<f32>,
    b2: Vec<f32>,
    /// w3: (1, 32)
    w3: Vec<f32>,
    b3: f32,
    pub threshold: f32,
}

impl NeuralTypoScorer {
    pub fn load(npz_path: &Path) -> io::Result<Self> {
        let d = load_npz(npz_path)?;
        let mean = d["feat_mean"].as_f32()?.to_vec();
        let std = d["feat_std"].as_f32()?.iter().map(|&v| v.max(1e-6)).collect();
        Ok(Self {
            mean,
            std,
            w1: d["w1"].as_f32()?.to_vec(),
            b1: d["b1"].as_f32()?.to_vec(),
            w2: d["w2"].as_f32()?.to_vec(),
            b2: d["b2"].as_f32()?.to_vec(),
            w3: d["w3"].as_f32()?.to_vec(),
            b3: d["b3"].as_f32()?[0],
            threshold: d["threshold"].as_f32()?[0],
        })
    }

    pub fn predict_prob(&self, feats: &[f32; 32]) -> f32 {
        let mut x = [0.0f32; 32];
        for i in 0..32 {
            x[i] = (feats[i] - self.mean[i]) / self.std[i];
        }
        let mut h1 = [0.0f32; 64];
        for r in 0..64 {
            let mut s = self.b1[r];
            let row = &self.w1[r * 32..(r + 1) * 32];
            for c in 0..32 {
                s += row[c] * x[c];
            }
            h1[r] = gelu(s);
        }
        let mut h2 = [0.0f32; 32];
        for r in 0..32 {
            let mut s = self.b2[r];
            let row = &self.w2[r * 64..(r + 1) * 64];
            for c in 0..64 {
                s += row[c] * h1[c];
            }
            h2[r] = gelu(s);
        }
        let mut logit = self.b3;
        for c in 0..32 {
            logit += self.w3[c] * h2[c];
        }
        sigmoid(logit)
    }
}

#[derive(Debug, Clone)]
pub struct TypoPrediction {
    pub target: String,
    pub target_zipf: f32,
    pub prob: f32,
    pub align: AlignResult,
    pub runner_up: Option<String>,
    pub runner_up_zipf: f32,
    pub runner_up_align: Option<AlignResult>,
    pub candidates: Vec<(String, f32, AlignResult)>,
}

pub struct NoisyChannelTypoEngine {
    pub layout: Layout,
    pub index: SkipBigramIndex,
    pub scorer: Option<NeuralTypoScorer>,
}

impl NoisyChannelTypoEngine {
    pub fn build(layout: Layout, wf: &WordFreqTable, mlp_path: Option<&Path>) -> Self {
        let index = SkipBigramIndex::build(layout, wf);
        let scorer = mlp_path
            .filter(|p| p.exists())
            .and_then(|p| NeuralTypoScorer::load(p).ok());
        Self {
            layout,
            index,
            scorer,
        }
    }

    pub fn retrieve_and_align(&self, typed: &str, top_k: usize) -> Vec<(String, f32, AlignResult)> {
        let cands = self.index.retrieve(typed, top_k);
        if cands.is_empty() {
            return Vec::new();
        }
        let mut aligned: Vec<(f32, String, f32, AlignResult)> = cands
            .into_iter()
            .map(|(w, z)| {
                let al = keyboard_align(typed, &w, self.layout);
                (rank_score(z, al), w, z, al)
            })
            .collect();
        aligned.sort_by(|a, b| b.0.total_cmp(&a.0));
        aligned
            .into_iter()
            .map(|(_, w, z, al)| (w, z, al))
            .collect()
    }

    pub fn predict(
        &self,
        typed: &str,
        cur_zipf: f32,
        char_lm: &NeuralCharLM,
        top_k: usize,
    ) -> Option<TypoPrediction> {
        let scorer = self.scorer.as_ref()?;
        if typed.chars().count() < 4 {
            return None;
        }
        let aligned = self.retrieve_and_align(typed, top_k);
        if aligned.is_empty() {
            return None;
        }
        let (c1, z1, al1) = &aligned[0];
        if al1.cost > 3.6 || al1.dl_ops > 4 {
            return None;
        }
        let (c2, z2, al2) = if aligned.len() > 1 {
            (Some(aligned[1].0.as_str()), aligned[1].1, Some(aligned[1].2))
        } else {
            (None, 0.0, None)
        };
        let close_cands = aligned
            .iter()
            .skip(1)
            .filter(|(_, _, al)| al.cost <= al1.cost + 0.85)
            .count();

        let feats = extract_features(
            typed,
            self.layout,
            c1,
            *z1,
            *al1,
            c2,
            z2,
            al2,
            close_cands,
            cur_zipf,
            char_lm,
            &self.index.word_to_zipf,
        );
        let prob = scorer.predict_prob(&feats);
        Some(TypoPrediction {
            target: c1.clone(),
            target_zipf: *z1,
            prob,
            align: *al1,
            runner_up: c2.map(|s| s.to_string()),
            runner_up_zipf: z2,
            runner_up_align: al2,
            candidates: aligned,
        })
    }
}

#[allow(clippy::too_many_arguments)]
pub fn extract_features(
    typed: &str,
    layout: Layout,
    c1: &str,
    z1: f32,
    al1: AlignResult,
    c2: Option<&str>,
    z2: f32,
    al2: Option<AlignResult>,
    close_cands: usize,
    cur_zipf: f32,
    char_lm: &NeuralCharLM,
    word_to_zipf: &FxHashMap<String, f32>,
) -> [f32; 32] {
    let cur_lm = char_lm.mean_log_prob(typed);
    let cand_lm = char_lm.mean_log_prob(c1);
    let delta_lm = cand_lm - cur_lm;

    let len_t = typed.chars().count() as f32;
    let len_c = c1.chars().count() as f32;
    let cost_per_char = al1.cost / len_c.max(1.0);
    let dl_per_char = al1.dl_ops as f32 / len_c.max(1.0);

    let rs1 = rank_score(z1, al1);
    let (cost_margin, joint_margin, second_z) = match (c2, al2) {
        (Some(_), Some(a2)) => {
            let rs2 = rank_score(z2, a2);
            ((a2.cost - al1.cost).min(6.0), (rs1 - rs2).min(8.0), z2)
        }
        _ => (6.0, 8.0, 0.0),
    };

    let (split_z, _, _) = best_missing_space_split(typed, word_to_zipf);
    let morph = if is_valid_morph_form(typed, layout, word_to_zipf, false) {
        1.0
    } else {
        0.0
    };
    let first_match = if typed.chars().next() == c1.chars().next() && !typed.is_empty() {
        1.0
    } else {
        0.0
    };
    let last_match = if typed.chars().last() == c1.chars().last() && !typed.is_empty() {
        1.0
    } else {
        0.0
    };

    [
        len_t,
        len_c,
        len_t - len_c,
        cur_zipf,
        z1,
        cur_lm,
        cand_lm,
        delta_lm,
        al1.cost,
        cost_per_char,
        al1.dl_ops as f32,
        dl_per_char,
        al1.sub_adj as f32,
        al1.sub_far as f32,
        al1.ins_dbl_adj as f32,
        al1.ins_adj as f32,
        al1.ins_echo as f32,
        al1.ins_far as f32,
        al1.del_cnt as f32,
        al1.del_dbl as f32,
        al1.swap_xhand as f32,
        al1.swap_shand as f32,
        al1.rot3_cnt as f32,
        al1.sofit_cnt as f32,
        first_match,
        last_match,
        cost_margin,
        joint_margin,
        second_z,
        (close_cands.min(10)) as f32,
        split_z,
        morph,
    ]
}
