//! Physical keyboard-aware noisy-channel alignment & ultra-fast skip-bigram candidate retrieval.

use rustc_hash::{FxHashMap, FxHashSet};

use crate::keycodes::Layout;
use crate::wordfreq::WordFreqTable;

pub fn modern_en_supplement(word: &str) -> f32 {
    match word {
        "anthropic" | "chatgpt" | "chromadb" | "clickhouse" | "deepseek" | "dependabot"
        | "elevenlabs" | "excalidraw" | "fastapi" | "huggingface" | "langchain" | "langgraph"
        | "llamaindex" | "midjourney" | "nextjs" | "notebooklm" | "ollama" | "openai"
        | "openrouter" | "posthog" | "supabase" | "sveltekit" | "tailwindcss" | "turborepo"
        | "vercel" => 3.8,
        _ => 0.0,
    }
}

const MODERN_EN_WORDS: &[&str] = &[
    "anthropic", "chatgpt", "chromadb", "clickhouse", "deepseek", "dependabot", "elevenlabs",
    "excalidraw", "fastapi", "huggingface", "langchain", "langgraph", "llamaindex", "midjourney",
    "nextjs", "notebooklm", "ollama", "openai", "openrouter", "posthog", "supabase", "sveltekit",
    "tailwindcss", "turborepo", "vercel",
];

fn key_pos(ch: char, layout: Layout) -> Option<(i32, f32)> {
    let rows: [&str; 3] = match layout {
        Layout::Us => ["qwertyuiop", "asdfghjkl;", "zxcvbnm,./"],
        Layout::Il => ["/'קראטוןםפ", "שדגכעיחלךף", "זסבהנמצתץ."],
    };
    for (r, row) in rows.iter().enumerate() {
        for (c, rc) in row.chars().enumerate() {
            if rc == ch {
                return Some((r as i32, c as f32 + (r as f32) * 0.5));
            }
        }
    }
    None
}

fn key_hand(ch: char, layout: Layout) -> i8 {
    match layout {
        Layout::Us => {
            if "qwertasdfgzxcvb".contains(ch) {
                0
            } else if "yuiophjkl;nm,./".contains(ch) {
                1
            } else {
                -1
            }
        }
        Layout::Il => {
            if "/'קראשדגכעזסבהנ".contains(ch) {
                0
            } else if "טוןםפיחלךףמצתץ.".contains(ch) {
                1
            } else {
                -1
            }
        }
    }
}

pub fn key_distance(a: char, b: char, layout: Layout) -> f32 {
    if a == b {
        return 0.0;
    }
    match (key_pos(a, layout), key_pos(b, layout)) {
        (Some((ra, ca)), Some((rb, cb))) => {
            let dr = (ra - rb) as f32;
            let dc = ca - cb;
            (dr * dr + dc * dc).sqrt()
        }
        _ => 9.9,
    }
}

#[inline]
fn is_he_sofit_pair(a: char, b: char) -> bool {
    matches!(
        (a, b),
        ('מ', 'ם')
            | ('ם', 'מ')
            | ('נ', 'ן')
            | ('ן', 'נ')
            | ('צ', 'ץ')
            | ('ץ', 'צ')
            | ('פ', 'ף')
            | ('ף', 'פ')
            | ('כ', 'ך')
            | ('ך', 'כ')
    )
}

pub fn alphabet_chars(layout: Layout) -> &'static str {
    match layout {
        Layout::Us => "abcdefghijklmnopqrstuvwxyz",
        Layout::Il => "אבגדהוזחטיכךלמםנןסעפףצץקרשת",
    }
}

#[derive(Debug, Clone, Copy)]
pub struct AlignResult {
    pub cost: f32,
    pub dl_ops: i32,
    pub sub_adj: i32,
    pub sub_far: i32,
    pub ins_dbl_adj: i32,
    pub ins_adj: i32,
    pub ins_echo: i32,
    pub ins_far: i32,
    pub del_cnt: i32,
    pub del_dbl: i32,
    pub swap_xhand: i32,
    pub swap_shand: i32,
    pub rot3_cnt: i32,
    pub sofit_cnt: i32,
}

const OP_MATCH: u8 = 0;
const OP_SUB_ADJ: u8 = 1;
const OP_SUB_FAR: u8 = 2;
const OP_SOFIT: u8 = 3;
const OP_INS_DBL: u8 = 4;
const OP_INS_ECHO: u8 = 5;
const OP_INS_ADJ: u8 = 6;
const OP_INS_FAR: u8 = 7;
const OP_DEL_DBL: u8 = 8;
const OP_DEL: u8 = 9;
const OP_SWAP_XH: u8 = 10;
const OP_SWAP_SH: u8 = 11;
const OP_ROT3: u8 = 12;

pub fn keyboard_align(typed_s: &str, target_s: &str, layout: Layout) -> AlignResult {
    let typed: Vec<char> = typed_s.chars().collect();
    let target: Vec<char> = target_s.chars().collect();
    let n = typed.len();
    let m = target.len();
    let stride = m + 1;
    let is_il = layout == Layout::Il;

    let mut dp = vec![1e9f32; (n + 1) * stride];
    let mut bp = vec![0u8; (n + 1) * stride];
    dp[0] = 0.0;

    for j in 1..=m {
        let is_dbl = (j >= 2 && target[j - 1] == target[j - 2]) || (j < m && target[j - 1] == target[j]);
        let c = if is_dbl { 0.48 } else { 1.12 };
        dp[j] = dp[j - 1] + c;
        bp[j] = if is_dbl { OP_DEL_DBL } else { OP_DEL };
    }

    for i in 1..=n {
        let ch = typed[i - 1];
        let (c, op) = if i >= 2 && ch == typed[i - 2] {
            (0.45, OP_INS_ECHO)
        } else if m > 0 && key_distance(ch, target[0], layout) <= 1.45 {
            (0.58, OP_INS_ADJ)
        } else if i == 1 && m >= 2 && target[1..m.min(4)].contains(&ch) {
            (0.68, OP_INS_ECHO)
        } else {
            (1.55, OP_INS_FAR)
        };
        dp[i * stride] = dp[(i - 1) * stride] + c;
        bp[i * stride] = op;
    }

    for i in 1..=n {
        let tc = typed[i - 1];
        let row = i * stride;
        let prev_row = (i - 1) * stride;
        for j in 1..=m {
            let wc = target[j - 1];

            // 1) Match / Substitution
            let (mut best, mut best_op) = if tc == wc {
                (dp[prev_row + j - 1], OP_MATCH)
            } else {
                let (sub_c, sub_op) = if is_il && is_he_sofit_pair(tc, wc) {
                    (0.35, OP_SOFIT)
                } else {
                    let d = key_distance(tc, wc, layout);
                    if d <= 1.05 {
                        (0.55, OP_SUB_ADJ)
                    } else if d <= 1.45 {
                        (0.78, OP_SUB_ADJ)
                    } else if d <= 2.15 {
                        (1.40, OP_SUB_FAR)
                    } else {
                        (2.15, OP_SUB_FAR)
                    }
                };
                (dp[prev_row + j - 1] + sub_c, sub_op)
            };

            // 2) Insertion
            let prev_phys = if i >= 2 && matches!(bp[prev_row + j], OP_SWAP_XH | OP_SWAP_SH) {
                typed[i - 2]
            } else {
                target[j - 1]
            };
            let d_prev = key_distance(tc, prev_phys, layout);
            let d_next = if j < m {
                key_distance(tc, target[j], layout)
            } else {
                9.9
            };
            let (ins_c, ins_op) = if j < m
                && prev_phys != target[j]
                && d_prev <= 1.45
                && d_next <= 1.45
                && tc != prev_phys
                && tc != target[j]
            {
                (0.38, OP_INS_DBL)
            } else if (i >= 2 && tc == typed[i - 2]) || tc == target[j - 1] {
                (0.45, OP_INS_ECHO)
            } else if d_prev <= 1.45 || d_next <= 1.45 {
                (0.58, OP_INS_ADJ)
            } else if (i >= 3 && tc == typed[i - 3])
                || (j >= 2 && tc == target[j - 2])
                || (j + 1 < m && tc == target[j + 1])
                || (j + 2 < m && tc == target[j + 2])
            {
                (0.68, OP_INS_ECHO)
            } else {
                (1.55, OP_INS_FAR)
            };
            let cand_ins = dp[prev_row + j] + ins_c;
            if cand_ins < best {
                best = cand_ins;
                best_op = ins_op;
            }

            // 3) Deletion / Omission
            let is_dbl =
                (j >= 2 && wc == target[j - 2]) || (j < m && wc == target[j]);
            let (del_c, del_op) = if is_dbl {
                (0.48, OP_DEL_DBL)
            } else if j > 1 && j < m {
                (0.85, OP_DEL)
            } else {
                (1.12, OP_DEL)
            };
            let cand_del = dp[row + j - 1] + del_c;
            if cand_del < best {
                best = cand_del;
                best_op = del_op;
            }

            // 4) Adjacent transposition
            if i >= 2 && j >= 2 && tc == target[j - 2] && typed[i - 2] == wc && tc != wc {
                let ha = key_hand(tc, layout);
                let hb = key_hand(wc, layout);
                let xh = ha >= 0 && hb >= 0 && ha != hb;
                let sw_c = if xh { 0.42 } else { 0.58 };
                let cand_sw = dp[(i - 2) * stride + (j - 2)] + sw_c;
                if cand_sw < best {
                    best = cand_sw;
                    best_op = if xh { OP_SWAP_XH } else { OP_SWAP_SH };
                }
            }

            // 5) 3-char cyclic rollover
            if i >= 3 && j >= 3 {
                let (t0, t1, t2) = (typed[i - 3], typed[i - 2], tc);
                let (w0, w1, w2) = (target[j - 3], target[j - 2], wc);
                if (t0 == w1 && t1 == w2 && t2 == w0) || (t0 == w2 && t1 == w0 && t2 == w1) {
                    let cand_r3 = dp[(i - 3) * stride + (j - 3)] + 0.92;
                    if cand_r3 < best {
                        best = cand_r3;
                        best_op = OP_ROT3;
                    }
                }
            }

            dp[row + j] = best;
            bp[row + j] = best_op;
        }
    }

    let (mut i, mut j) = (n, m);
    let mut r = AlignResult {
        cost: (dp[n * stride + m] * 10000.0).round() / 10000.0,
        dl_ops: 0,
        sub_adj: 0,
        sub_far: 0,
        ins_dbl_adj: 0,
        ins_adj: 0,
        ins_echo: 0,
        ins_far: 0,
        del_cnt: 0,
        del_dbl: 0,
        swap_xhand: 0,
        swap_shand: 0,
        rot3_cnt: 0,
        sofit_cnt: 0,
    };

    while i > 0 || j > 0 {
        match bp[i * stride + j] {
            OP_MATCH => {
                i -= 1;
                j -= 1;
            }
            OP_SUB_ADJ => {
                r.sub_adj += 1;
                r.dl_ops += 1;
                i -= 1;
                j -= 1;
            }
            OP_SUB_FAR => {
                r.sub_far += 1;
                r.dl_ops += 1;
                i -= 1;
                j -= 1;
            }
            OP_SOFIT => {
                r.sofit_cnt += 1;
                r.dl_ops += 1;
                i -= 1;
                j -= 1;
            }
            OP_INS_DBL => {
                r.ins_dbl_adj += 1;
                r.dl_ops += 1;
                i -= 1;
            }
            OP_INS_ECHO => {
                r.ins_echo += 1;
                r.dl_ops += 1;
                i -= 1;
            }
            OP_INS_ADJ => {
                r.ins_adj += 1;
                r.dl_ops += 1;
                i -= 1;
            }
            OP_INS_FAR => {
                r.ins_far += 1;
                r.dl_ops += 1;
                i -= 1;
            }
            OP_DEL_DBL => {
                r.del_dbl += 1;
                r.del_cnt += 1;
                r.dl_ops += 1;
                j -= 1;
            }
            OP_DEL => {
                r.del_cnt += 1;
                r.dl_ops += 1;
                j -= 1;
            }
            OP_SWAP_XH => {
                r.swap_xhand += 1;
                r.dl_ops += 1;
                i -= 2;
                j -= 2;
            }
            OP_SWAP_SH => {
                r.swap_shand += 1;
                r.dl_ops += 1;
                i -= 2;
                j -= 2;
            }
            OP_ROT3 => {
                r.rot3_cnt += 1;
                r.dl_ops += 2;
                i -= 3;
                j -= 3;
            }
            _ => break,
        }
    }
    r
}

/// Compact 32-bit key for a 2-char skip-gram `(c1, c2)` packed into `u64` (zero heap alloc!).
#[inline]
fn pack_gram(a: char, b: char) -> u64 {
    ((a as u64) << 32) | (b as u64)
}

fn word_skip_grams(chars: &[char], out: &mut Vec<u64>) {
    out.clear();
    let n = chars.len();
    if n >= 1 {
        out.push(pack_gram('^', chars[0]));
        out.push(pack_gram(chars[n - 1], '$'));
    }
    if n >= 2 {
        out.push(pack_gram('^', chars[1]));
        out.push(pack_gram(chars[n - 2], '$'));
        for k in 0..n - 1 {
            out.push(pack_gram(chars[k], chars[k + 1]));
        }
    }
    if n >= 3 {
        for k in 0..n - 2 {
            out.push(pack_gram(chars[k], chars[k + 2]));
        }
    }
    out.sort_unstable();
    out.dedup();
}

pub struct SkipBigramIndex {
    pub layout: Layout,
    pub words: Vec<String>,
    pub zipfs: Vec<f32>,
    pub word_lens: Vec<u8>,
    pub word_to_zipf: FxHashMap<String, f32>,
    postings: FxHashMap<(u8, u64), Vec<u32>>,
}

impl SkipBigramIndex {
    pub fn build(layout: Layout, wf: &WordFreqTable) -> Self {
        let max_words = if layout == Layout::Us { 75_000 } else { 90_000 };
        let min_zipf = if layout == Layout::Us { 2.0f32 } else { 2.2f32 };
        let min_zipf_long = min_zipf - 0.25;
        let alpha: FxHashSet<char> = alphabet_chars(layout).chars().collect();

        let mut short_filtered: Vec<(f32, String)> = Vec::new();
        let mut long_filtered: Vec<(f32, String)> = Vec::new();
        let mut seen: FxHashSet<String> = FxHashSet::default();

        for (w, z) in &wf.words {
            let z = *z;
            let char_len = w.chars().count();
            if char_len < 2 || char_len > 22 {
                continue;
            }
            if !w.chars().all(|c| alpha.contains(&c)) {
                continue;
            }
            let z_eff = if layout == Layout::Us {
                z.max(modern_en_supplement(w))
            } else {
                z
            };
            if char_len <= 8 {
                if z_eff >= min_zipf && short_filtered.len() < max_words {
                    seen.insert(w.clone());
                    short_filtered.push((z_eff, w.clone()));
                }
            } else if z_eff >= min_zipf_long && long_filtered.len() < 30_000 {
                seen.insert(w.clone());
                long_filtered.push((z_eff, w.clone()));
            }
        }

        if layout == Layout::Us {
            for &mw in MODERN_EN_WORDS {
                if !seen.contains(mw) {
                    let clen = mw.chars().count();
                    if clen <= 8 {
                        short_filtered.push((3.8, mw.to_string()));
                    } else {
                        long_filtered.push((3.8, mw.to_string()));
                    }
                }
            }
        }

        let total = short_filtered.len() + long_filtered.len();
        let mut words = Vec::with_capacity(total);
        let mut zipfs = Vec::with_capacity(total);
        let mut word_lens = Vec::with_capacity(total);
        let mut word_to_zipf = FxHashMap::with_capacity_and_hasher(total, Default::default());
        let mut postings: FxHashMap<(u8, u64), Vec<u32>> = FxHashMap::default();
        let mut chars_buf = Vec::with_capacity(24);
        let mut grams_buf = Vec::with_capacity(48);

        for (z, w) in short_filtered.into_iter().chain(long_filtered.into_iter()) {
            let idx = words.len() as u32;
            chars_buf.clear();
            chars_buf.extend(w.chars());
            let wlen = chars_buf.len() as u8;
            word_skip_grams(&chars_buf, &mut grams_buf);
            for &g in &grams_buf {
                postings.entry((wlen, g)).or_default().push(idx);
            }
            word_to_zipf.insert(w.clone(), z);
            words.push(w);
            zipfs.push(z);
            word_lens.push(wlen);
        }

        Self {
            layout,
            words,
            zipfs,
            word_lens,
            word_to_zipf,
            postings,
        }
    }

    pub fn retrieve(&self, typed: &str, top_k: usize) -> Vec<(String, f32)> {
        let chars: Vec<char> = typed.chars().collect();
        let n = chars.len();
        if n < 2 {
            return Vec::new();
        }
        let max_len_diff = if n <= 4 { 1 } else if n <= 7 { 2 } else { 3 };

        let mut counts = vec![0u8; self.words.len()];
        let mut grams = Vec::with_capacity(48);
        word_skip_grams(&chars, &mut grams);
        let lo_len = n.saturating_sub(max_len_diff).max(2) as u8;
        let hi_len = (n + max_len_diff).min(22) as u8;

        for wl in lo_len..=hi_len {
            for &g in &grams {
                if let Some(arr) = self.postings.get(&(wl, g)) {
                    for &idx in arr {
                        counts[idx as usize] = counts[idx as usize].saturating_add(1);
                    }
                }
            }
        }

        // Exact DL=1 recall for short/medium words
        let mut exact_dl1: FxHashSet<String> = FxHashSet::default();
        if n <= 7 {
            let alpha = alphabet_chars(self.layout);
            let mut buf = String::with_capacity(typed.len() + 4);
            // deletions
            for i in 0..n {
                buf.clear();
                for (k, &c) in chars.iter().enumerate() {
                    if k != i {
                        buf.push(c);
                    }
                }
                if self.word_to_zipf.contains_key(&buf) && buf != typed {
                    exact_dl1.insert(buf.clone());
                }
            }
            // swaps
            for i in 0..n - 1 {
                if chars[i] != chars[i + 1] {
                    buf.clear();
                    for &c in &chars[..i] {
                        buf.push(c);
                    }
                    buf.push(chars[i + 1]);
                    buf.push(chars[i]);
                    for &c in &chars[i + 2..] {
                        buf.push(c);
                    }
                    if self.word_to_zipf.contains_key(&buf) && buf != typed {
                        exact_dl1.insert(buf.clone());
                    }
                }
            }
            // substitutions
            for i in 0..n {
                for ch in alpha.chars() {
                    if ch != chars[i] {
                        buf.clear();
                        for (k, &c) in chars.iter().enumerate() {
                            buf.push(if k == i { ch } else { c });
                        }
                        if self.word_to_zipf.contains_key(&buf) {
                            exact_dl1.insert(buf.clone());
                        }
                    }
                }
            }
            // insertions
            for i in 0..=n {
                for ch in alpha.chars() {
                    buf.clear();
                    for &c in &chars[..i] {
                        buf.push(c);
                    }
                    buf.push(ch);
                    for &c in &chars[i..] {
                        buf.push(c);
                    }
                    if self.word_to_zipf.contains_key(&buf) {
                        exact_dl1.insert(buf.clone());
                    }
                }
            }
        }

        let mut exact_rot3: FxHashSet<String> = FxHashSet::default();
        if (4..=10).contains(&n) {
            let mut buf = String::with_capacity(typed.len() + 4);
            for i in 0..n - 2 {
                let (a, b, c) = (chars[i], chars[i + 1], chars[i + 2]);
                for perm in [[b, c, a], [c, a, b]] {
                    buf.clear();
                    for &ch in &chars[..i] {
                        buf.push(ch);
                    }
                    for &ch in &perm {
                        buf.push(ch);
                    }
                    for &ch in &chars[i + 3..] {
                        buf.push(ch);
                    }
                    if buf != typed
                        && self.word_to_zipf.contains_key(&buf)
                        && !exact_dl1.contains(&buf)
                    {
                        exact_rot3.insert(buf.clone());
                    }
                }
            }
        }

        let mut dl1_ranked: Vec<(f32, String)> = exact_dl1
            .into_iter()
            .filter_map(|c| self.word_to_zipf.get(&c).map(|&z| (z, c)))
            .collect();
        dl1_ranked.sort_by(|a, b| b.0.total_cmp(&a.0));

        let dl1_cap = if top_k >= 8 {
            (top_k - 6).max((top_k * 3) / 4)
        } else {
            top_k
        };
        let mut out: Vec<(String, f32)> = Vec::with_capacity(top_k);
        let mut seen: FxHashSet<String> = FxHashSet::default();
        for (z, c) in dl1_ranked.iter().take(dl1_cap) {
            seen.insert(c.clone());
            out.push((c.clone(), *z));
        }

        if !exact_rot3.is_empty() {
            let mut rot3_ranked: Vec<(f32, String)> = exact_rot3
                .into_iter()
                .filter(|c| !seen.contains(c))
                .filter_map(|c| self.word_to_zipf.get(&c).map(|&z| (z, c)))
                .collect();
            rot3_ranked.sort_by(|a, b| b.0.total_cmp(&a.0));
            for (z, c) in rot3_ranked.into_iter().take(4) {
                if out.len() >= top_k {
                    break;
                }
                seen.insert(c.clone());
                out.push((c, z));
            }
        }

        let min_hits: u8 = if n <= 5 { 2 } else if n <= 8 { 3 } else { 4 };
        let mut sb_scored: Vec<(f32, usize)> = Vec::new();
        let nf = n as f32;
        for (idx, &cnt) in counts.iter().enumerate() {
            if cnt >= min_hits {
                let score = (cnt as f32 * 2.0) / (nf + self.word_lens[idx] as f32)
                    + self.zipfs[idx] * 0.08;
                sb_scored.push((score, idx));
            }
        }
        sb_scored.sort_by(|a, b| b.0.total_cmp(&a.0));
        for (_, idx) in sb_scored {
            if out.len() >= top_k {
                break;
            }
            let w = &self.words[idx];
            if w == typed || seen.contains(w) {
                continue;
            }
            seen.insert(w.clone());
            out.push((w.clone(), self.zipfs[idx]));
        }

        if out.len() < top_k {
            for (z, c) in dl1_ranked.into_iter().skip(dl1_cap) {
                if out.len() >= top_k {
                    break;
                }
                if !seen.contains(&c) {
                    seen.insert(c.clone());
                    out.push((c, z));
                }
            }
        }
        out
    }
}
