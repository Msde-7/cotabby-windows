//! Extended minor-typo detection heuristics ported from Python `retype/detector.py`.
//!
//! Combines exact noisy-channel edit generation (repetitions, adjacent swaps, omissions,
//! physical keyboard-adjacent insertions, 3-char rollovers/reversals, shifted doubles,
//! anchored swap+omit), CharGRU-LM log-probability scoring, TypoMLP neural abstention,
//! and ContextGRU-LM disambiguation with strict zero-false-positive gates.

use rustc_hash::FxHashSet;

use crate::detector::{LanguageDetector, TypoDecision};
use crate::keyboard_align::{alphabet_chars, key_distance};
use crate::keycodes::{render_keystrokes, KeyStroke, Layout};
use crate::neural_lm::NeuralCharLM;
use crate::typo_model::{
    best_missing_space_split, is_us_uk_spelling_twin, is_valid_morph_form,
};
use crate::wordfreq::WordFreqTable;

const HEBREW_PROCLITIC_CHARS: &[char] = &['ו', 'ה', 'ב', 'ל', 'כ', 'מ', 'ש'];
const HEBREW_PROCLITIC_DOUBLES: &[char] = &['ב', 'ה', 'ל', 'מ', 'ו', 'ש'];
const US_LEAD_INS_PROTECTED: &str = "acdfgkmpqrsvx";
const TECH_COMPOUND_SUFFIXES: &[&str] = &[
    "db", "js", "sql", "api", "cli", "sdk", "gpu", "cpu", "llm", "mcp",
];

const EN_CONTRACTIONS: &[&str] = &[
    "don't", "can't", "won't", "isn't", "aren't", "wasn't", "weren't", "didn't", "doesn't",
    "haven't", "hasn't", "hadn't", "shouldn't", "couldn't", "wouldn't", "you're", "we're",
    "they're", "it's", "that's", "what's", "there's", "here's", "who's", "let's", "i'm", "i've",
    "i'll", "i'd", "you've", "you'll", "you'd", "we've", "we'll", "we'd", "they've", "they'll",
    "they'd", "he's", "she's",
];

/// Lowercase-only unambiguous dev/chat acronym adjacent-swap typos whose targets are absent
/// from wordfreq (e.g. `ptla` -> `ptal`, `lgmt` -> `lgtm`, `tdlr` -> `tldr`).
pub fn en_lower_acronym_typo(word: &str) -> Option<&'static str> {
    match word {
        "ptla" => Some("ptal"),
        "lgmt" => Some("lgtm"),
        "tdlr" => Some("tldr"),
        _ => None,
    }
}

/// Physical keyboard adjacency matching Python `_keys_adjacent` (Euclidean distance <= 1.25).
#[inline]
pub fn keys_adjacent(a: char, b: char, layout: Layout) -> bool {
    a != b && key_distance(a, b, layout) <= 1.25
}

/// Collapse consecutive duplicate letters (e.g. `dillema` -> `dilema`, `dilemma` -> `dilema`).
pub fn dedup_skeleton(word: &str) -> String {
    let mut out = String::with_capacity(word.len());
    let mut prev: Option<char> = None;
    for ch in word.chars() {
        if prev != Some(ch) {
            out.push(ch);
            prev = Some(ch);
        }
    }
    out
}

/// Contiguous ASCII vowel runs in order (used by shifted-double consonant matching).
pub fn vowel_runs(word: &str) -> Vec<String> {
    let mut runs = Vec::new();
    let mut cur = String::new();
    for ch in word.chars() {
        if matches!(ch, 'a' | 'e' | 'i' | 'o' | 'u') {
            cur.push(ch);
        } else if !cur.is_empty() {
            runs.push(std::mem::take(&mut cur));
        }
    }
    if !cur.is_empty() {
        runs.push(cur);
    }
    runs
}

/// True when `word` is pure multi-repeat key-chatter of `cand` (e.g. `suggggeestions` ->
/// `suggestions`), while protecting expressive elongations (`gooood`, `pleeease`, `yessss`).
pub fn is_key_chatter_of(word: &str, cand: &str) -> bool {
    let w_chars: Vec<char> = word.chars().collect();
    let c_chars: Vec<char> = cand.chars().collect();
    if w_chars.len() <= c_chars.len() || c_chars.len() < 6 {
        return false;
    }
    let rle = |cs: &[char]| -> Vec<(char, usize)> {
        let mut out: Vec<(char, usize)> = Vec::new();
        for &ch in cs {
            if let Some(last) = out.last_mut() {
                if last.0 == ch {
                    last.1 += 1;
                    continue;
                }
            }
            out.push((ch, 1));
        }
        out
    };
    let rl = rle(&w_chars);
    let rc = rle(&c_chars);
    if rl.len() != rc.len() || rl.last().map_or(false, |&(_, n)| n >= 3) {
        return false;
    }
    let mut stretched: Vec<(char, usize, usize)> = Vec::new();
    for (&(ch1, n1), &(ch2, n2)) in rl.iter().zip(rc.iter()) {
        if ch1 != ch2 || n1 < n2 {
            return false;
        }
        if n1 > n2 {
            stretched.push((ch1, n1, n2));
        }
    }
    if stretched.is_empty() {
        return false;
    }
    if stretched.len() == 1 {
        let (ch, n1, _) = stretched[0];
        if matches!(ch, 'a' | 'e' | 'i' | 'o' | 'u' | 'y') {
            return false;
        }
        if let Some(&(last_ch, last_n)) = rl.last() {
            if last_ch == ch && last_n == n1 {
                return false;
            }
        }
        return n1 >= 3;
    }
    true
}

/// Fast banded Damerau-Levenshtein distance capped at `max_d + 1`.
pub fn dl_le(a: &str, b: &str, max_d: usize) -> usize {
    let cap = max_d + 1;
    let ac: Vec<char> = a.chars().collect();
    let bc: Vec<char> = b.chars().collect();
    let mut la = ac.len();
    let mut lb = bc.len();
    if la.abs_diff(lb) > max_d {
        return cap;
    }
    let mut start = 0;
    let m = la.min(lb);
    while start < m && ac[start] == bc[start] {
        start += 1;
    }
    if start == la && start == lb {
        return 0;
    }
    while la > start && lb > start && ac[la - 1] == bc[lb - 1] {
        la -= 1;
        lb -= 1;
    }
    let a_sl = &ac[start..la];
    let b_sl = &bc[start..lb];
    let na = a_sl.len();
    let nb = b_sl.len();
    if na == 0 {
        return if nb <= max_d { nb } else { cap };
    }
    if nb == 0 {
        return if na <= max_d { na } else { cap };
    }
    let mut prev2: Option<Vec<usize>> = None;
    let mut prev1: Vec<usize> = (0..=nb).collect();
    for i in 1..=na {
        let mut cur = vec![cap; nb + 1];
        cur[0] = i;
        let ai = a_sl[i - 1];
        let mut row_min = i;
        let j_lo = i.saturating_sub(max_d).max(1);
        let j_hi = nb.min(i + max_d);
        for j in j_lo..=j_hi {
            let sub_cost = if ai == b_sl[j - 1] { 0 } else { 1 };
            let mut v = prev1[j - 1] + sub_cost;
            if prev1[j] + 1 < v {
                v = prev1[j] + 1;
            }
            if cur[j - 1] + 1 < v {
                v = cur[j - 1] + 1;
            }
            if let Some(ref p2) = prev2 {
                if i > 1
                    && j > 1
                    && ai == b_sl[j - 2]
                    && a_sl[i - 2] == b_sl[j - 1]
                    && p2[j - 2] + 1 < v
                {
                    v = p2[j - 2] + 1;
                }
            }
            cur[j] = v;
            if v < row_min {
                row_min = v;
            }
        }
        if row_min > max_d {
            return cap;
        }
        prev2 = Some(prev1);
        prev1 = cur;
    }
    if prev1[nb] <= max_d {
        prev1[nb]
    } else {
        cap
    }
}

/// True iff every character of `small` appears in `big` in order.
pub fn is_subseq(small: &str, big: &str) -> bool {
    let mut it = big.chars();
    for ch in small.chars() {
        if !it.any(|b| b == ch) {
            return false;
        }
    }
    true
}

/// Return `(proclitic_prefix, stem)` splits for `0..=max_strip` leading Hebrew proclitics.
pub fn hebrew_proclitic_strips(word: &str, max_strip: usize, min_stem: usize) -> Vec<(String, String)> {
    let chars: Vec<char> = word.chars().collect();
    let mut out = vec![(String::new(), word.to_string())];
    if chars.len() <= min_stem {
        return out;
    }
    let limit = max_strip.min(chars.len() - min_stem);
    for k in 1..=limit {
        if !HEBREW_PROCLITIC_CHARS.contains(&chars[k - 1]) {
            break;
        }
        let pre: String = chars[..k].iter().collect();
        let stem: String = chars[k..].iter().collect();
        out.push((pre, stem));
    }
    out
}

/// Estimate Zipf strength for an OOV two-word English compound (e.g. `tailscale`, `autoswitch`,
/// `wireguard`, `fastapi`). Matches Python `_compound_zipf`: requires `len >= 6` with both halves
/// `len >= 3` and `z >= 3.8`, or a `>= 4`-char stem (`z >= 3.8`) plus an unambiguous tech suffix.
pub fn compound_zipf(word: &str, layout: Layout, wf: &WordFreqTable) -> f32 {
    if layout != Layout::Us || !word.is_ascii() || word.len() < 6 {
        return 0.0;
    }
    let mut best = 0.0f32;
    let n = word.len();
    for i in 3..=n - 3 {
        let z1 = wf.zipf(&word[..i]);
        if z1 < 3.8 {
            continue;
        }
        let z2 = wf.zipf(&word[i..]);
        if z2 < 3.8 {
            continue;
        }
        let score = z1.min(z2) - 0.3;
        if score > best {
            best = score;
        }
    }
    for &suf in TECH_COMPOUND_SUFFIXES {
        if word.ends_with(suf) && n >= suf.len() + 4 {
            let z1 = wf.zipf(&word[..n - suf.len()]);
            if z1 >= 3.8 {
                let score = z1 - 0.3;
                if score > best {
                    best = score;
                }
            }
        }
    }
    best
}

fn is_url_or_code_token(s: &str) -> bool {
    if s.contains("://")
        || s.contains('@')
        || s.contains('_')
        || s.contains("::")
        || s.contains("->")
        || s.contains("=>")
        || s.starts_with("--")
        || s.starts_with("./")
        || s.starts_with("~/")
    {
        return true;
    }
    let has_digit = s.chars().any(|c| c.is_ascii_digit());
    let has_alpha = s.chars().any(|c| c.is_alphabetic());
    if has_digit && has_alpha {
        return true;
    }
    let chars: Vec<char> = s.chars().collect();
    for i in 1..chars.len() {
        if chars[i - 1].is_ascii_lowercase() && chars[i].is_ascii_uppercase() {
            return true;
        }
    }
    false
}

fn strip_outer_punct(s: &str, layout: Layout) -> &str {
    let trim_chars: &[char] = match layout {
        Layout::Us => &[
            '.', ',', '!', '?', ';', ':', '"', '\'', '(', ')', '[', ']', '{', '}', '<', '>', '-',
        ],
        Layout::Il => &[
            '.', '!', '?', ':', '"', '(', ')', '[', ']', '{', '}', '<', '>', '-',
        ],
    };
    s.trim_matches(trim_chars)
}

fn is_valid_script(word: &str, layout: Layout) -> bool {
    if word.is_empty() {
        return false;
    }
    match layout {
        Layout::Us => word.chars().all(|c| c.is_ascii_alphabetic() || c == '\''),
        Layout::Il => word
            .chars()
            .all(|c| ('\u{05d0}'..='\u{05ea}').contains(&c) || c == '\'' || c == '"'),
    }
}

fn has_illegal_hebrew_sofit(word: &str) -> bool {
    let chars: Vec<char> = word.chars().collect();
    if chars.len() < 2 {
        return false;
    }
    chars[..chars.len() - 1]
        .iter()
        .any(|c| matches!(c, 'ך' | 'ם' | 'ן' | 'ף' | 'ץ'))
}

fn has_trailing_non_sofit(word: &str) -> bool {
    word.chars()
        .last()
        .map_or(false, |c| matches!(c, 'כ' | 'מ' | 'נ' | 'פ' | 'צ'))
}

fn preserve_case(src: &str, dst: &str) -> String {
    if src.is_empty() || dst.is_empty() {
        return dst.to_string();
    }
    let src_chars: Vec<char> = src.chars().collect();
    if src_chars.len() >= 2 && src_chars.iter().all(|c| !c.is_alphabetic() || c.is_uppercase()) {
        return dst.to_uppercase();
    }
    if src_chars[0].is_uppercase() {
        let mut out = String::with_capacity(dst.len());
        let mut it = dst.chars();
        if let Some(first) = it.next() {
            for uc in first.to_uppercase() {
                out.push(uc);
            }
        }
        out.extend(it);
        return out;
    }
    dst.to_string()
}

fn splice_delete(chars: &[char], idx: usize) -> String {
    let mut s = String::with_capacity(chars.len() * 2);
    for (k, &c) in chars.iter().enumerate() {
        if k != idx {
            s.push(c);
        }
    }
    s
}

fn splice_swap(chars: &[char], idx: usize) -> String {
    let mut s = String::with_capacity(chars.len() * 2);
    for &c in &chars[..idx] {
        s.push(c);
    }
    s.push(chars[idx + 1]);
    s.push(chars[idx]);
    for &c in &chars[idx + 2..] {
        s.push(c);
    }
    s
}

fn splice_insert(chars: &[char], idx: usize, ch: char) -> String {
    let mut s = String::with_capacity((chars.len() + 1) * 2);
    for &c in &chars[..idx] {
        s.push(c);
    }
    s.push(ch);
    for &c in &chars[idx..] {
        s.push(c);
    }
    s
}

fn splice_sub(chars: &[char], idx: usize, ch: char) -> String {
    let mut s = String::with_capacity(chars.len() * 2);
    for (k, &c) in chars.iter().enumerate() {
        s.push(if k == idx { ch } else { c });
    }
    s
}

#[allow(clippy::too_many_arguments)]
fn pick_best(
    cands: &FxHashSet<String>,
    low: &str,
    cur_z: f32,
    cur_lm_cache: &mut Option<f32>,
    wf: &WordFreqTable,
    lm: &NeuralCharLM,
    min_z: f32,
    min_gap: f32,
    min_z_over_cur: f32,
    min_dlm: f32,
    min_best_lm: Option<f32>,
) -> Option<(String, f32, f32)> {
    if cands.is_empty() {
        return None;
    }
    let comp_floor = min_z.min((min_z - min_gap).max(2.5));
    let mut scored: Vec<(f32, &str)> = Vec::new();
    for c in cands {
        let z = wf.zipf(c);
        if z >= comp_floor {
            scored.push((z, c.as_str()));
        }
    }
    if scored.is_empty() {
        return None;
    }
    scored.sort_by(|a, b| b.0.total_cmp(&a.0));
    let (best_z, best) = scored[0];
    if best_z < min_z {
        return None;
    }
    if scored.len() >= 2 && (best_z - scored[1].0) < min_gap {
        return None;
    }
    if cur_z > 0.0 && (best_z - cur_z) < min_z_over_cur {
        return None;
    }
    let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(low));
    let best_lm = lm.mean_log_prob(best);
    if let Some(mbl) = min_best_lm {
        if best_lm < mbl {
            return None;
        }
    }
    let dlm = best_lm - cur_lm;
    if dlm < min_dlm {
        return None;
    }
    Some((best.to_string(), best_z, dlm))
}

fn has_dl1_rival(
    chars: &[char],
    low: &str,
    target: &str,
    rival_floor: f32,
    cands_rep: &FxHashSet<String>,
    cands_swap: &FxHashSet<String>,
    cands_omit: &FxHashSet<String>,
    layout: Layout,
    wf: &WordFreqTable,
) -> bool {
    for c in cands_rep.iter().chain(cands_swap.iter()).chain(cands_omit.iter()) {
        if c != target && c != low && wf.zipf(c) >= rival_floor {
            return true;
        }
    }
    let n = chars.len();
    for i in 0..n {
        let del = splice_delete(chars, i);
        if del != target && del != low && wf.zipf(&del) >= rival_floor {
            return true;
        }
    }
    let alpha = alphabet_chars(layout);
    for i in 0..n {
        for ch in alpha.chars() {
            if ch != chars[i] {
                let sub = splice_sub(chars, i, ch);
                if sub != target && sub != low && wf.zipf(&sub) >= rival_floor {
                    return true;
                }
            }
        }
    }
    false
}

/// Fix common OOV English contraction typos like `sdon't` -> `don't`, `don'tr` -> `don't`,
/// `dno't` -> `don't`, `it''s` -> `it's`, `hav'ent` -> `haven't`.
fn fix_en_contraction(lower: &str, wf: &WordFreqTable) -> Option<String> {
    if EN_CONTRACTIONS.contains(&lower) {
        return None;
    }
    // Accidental double apostrophe: `it''s` -> `it's`, `don''t` -> `don't`
    if lower.contains("''") && lower.matches('\'').count() == 2 {
        let single = lower.replacen("''", "'", 1);
        if EN_CONTRACTIONS.contains(&single.as_str()) || wf.zipf(&single) >= 4.0 {
            return Some(single);
        }
    }
    let chars: Vec<char> = lower.chars().collect();
    let n = chars.len();
    if !(4..=12).contains(&n) {
        return None;
    }
    // 1) Leading adjacent graze: e.g. `sdon't` -> `don't`
    if key_distance(chars[0], chars[1], Layout::Us) <= 1.45 {
        let tail: String = chars[1..].iter().collect();
        if EN_CONTRACTIONS.contains(&tail.as_str()) {
            return Some(tail);
        }
    }
    // 2) Trailing adjacent graze: e.g. `don'tr` -> `don't`
    if key_distance(chars[n - 1], chars[n - 2], Layout::Us) <= 1.45 {
        let head: String = chars[..n - 1].iter().collect();
        if EN_CONTRACTIONS.contains(&head.as_str()) {
            return Some(head);
        }
    }
    // 3) Adjacent swap: e.g. `dno't` -> `don't`, `cna't` -> `can't`
    for i in 0..n - 1 {
        if chars[i] != chars[i + 1] {
            let cand = splice_swap(&chars, i);
            if EN_CONTRACTIONS.contains(&cand.as_str()) {
                return Some(cand);
            }
        }
    }
    // 4) Apostrophe shift within ±2: e.g. `hav'ent` -> `haven't`
    if let Some(ap) = chars.iter().position(|&c| c == '\'') {
        if chars.iter().filter(|&&c| c == '\'').count() == 1 {
            let letters: Vec<char> = chars.iter().copied().filter(|&c| c != '\'').collect();
            for pos in 1..letters.len() {
                if pos != ap && pos.abs_diff(ap) <= 2 {
                    let cand = splice_insert(&letters, pos, '\'');
                    if EN_CONTRACTIONS.contains(&cand.as_str()) {
                        return Some(cand);
                    }
                }
            }
        }
    }
    None
}

#[allow(clippy::too_many_arguments)]
fn try_context_real_word_fix(
    det: &LanguageDetector,
    raw: &str,
    lead: &str,
    core: &str,
    trail: &str,
    lower: &str,
    cur_z: f32,
    layout: Layout,
    prev_words: &[String],
) -> Option<TypoDecision> {
    let ctx = det.ctx(layout)?;
    if cur_z >= 5.2 {
        return None;
    }
    let engine = det.typo_engine(layout);
    let aligned = engine.retrieve_and_align(lower, 8);
    let mut cands = vec![lower.to_string()];
    let mut cand_meta: Vec<(String, f32, f32)> = Vec::new();
    for (w, z, al) in aligned {
        if al.dl_ops == 1
            && al.cost <= 0.90
            && z >= cur_z + 1.8
            && !is_us_uk_spelling_twin(lower, &w)
        {
            cands.push(w.clone());
            cand_meta.push((w, z, al.cost));
        }
    }
    if cand_meta.is_empty() {
        return None;
    }
    let scores = ctx.score_candidates(prev_words, &cands, &[]);
    let cur_lp = scores[0];
    let mut best: Option<(f32, usize)> = None;
    for (idx, &lp) in scores.iter().enumerate().skip(1) {
        if best.map_or(true, |(blp, _)| lp > blp) {
            best = Some((lp, idx - 1));
        }
    }
    let (best_lp, meta_idx) = best?;
    let gain = best_lp - cur_lp;
    if gain >= 5.5 && best_lp >= -7.5 {
        let (ref target, tz, _) = cand_meta[meta_idx];
        let fixed = format!("{lead}{}{trail}", preserve_case(core, target));
        return Some(TypoDecision {
            layout,
            from_text: raw.to_string(),
            to_text: fixed,
            kind: "ctx".to_string(),
            reason: format!("typo:ctx-real(gain={gain:+.1}, z:{cur_z:.1}->{tz:.1})"),
        });
    }
    None
}

fn make_decision(
    layout: Layout,
    raw: &str,
    lead: &str,
    core: &str,
    trail: &str,
    target: &str,
    kind: &str,
    reason: String,
) -> Option<TypoDecision> {
    let fixed = format!("{lead}{}{trail}", preserve_case(core, target));
    if fixed == raw {
        return None;
    }
    Some(TypoDecision {
        layout,
        from_text: raw.to_string(),
        to_text: fixed,
        kind: kind.to_string(),
        reason,
    })
}

/// Extended minor-typo suggestion combining Python `detector.py` heuristics with
/// SkipBigramIndex + keyboard-alignment + CharGRU-LM + TypoMLP + ContextGRU-LM.
pub fn suggest_minor_typo_extended(
    det: &LanguageDetector,
    keys: &[KeyStroke],
    layout: Layout,
    prev_words: &[String],
) -> Option<TypoDecision> {
    suggest_minor_typo_inner(det, keys, layout, prev_words, false)
}

fn suggest_minor_typo_inner(
    det: &LanguageDetector,
    keys: &[KeyStroke],
    layout: Layout,
    prev_words: &[String],
    from_trailing_hyphen: bool,
) -> Option<TypoDecision> {
    let raw = render_keystrokes(keys, layout);
    if raw.is_empty() || is_url_or_code_token(&raw) || raw.starts_with('-') {
        return None;
    }
    if layout == Layout::Us && raw.starts_with(':') {
        return None;
    }

    // Trailing single '-' glued onto a strictly-OOV 5+ char alphabetic word
    // (e.g. `proceeses-` -> `processes-`). Protects CLI flags and real words.
    if !from_trailing_hyphen
        && keys.len() >= 6
        && raw.ends_with('-')
        && !raw.ends_with("--")
        && !det.ignore_words.contains(&raw.to_lowercase())
    {
        let stem_raw = &raw[..raw.len() - 1];
        let stem_core = strip_outer_punct(stem_raw, layout);
        let stem_low = if layout == Layout::Us {
            stem_core.to_lowercase()
        } else {
            stem_core.to_string()
        };
        if stem_core.chars().count() >= 5
            && stem_core.chars().all(|c| c.is_alphabetic())
            && is_valid_script(&stem_low, layout)
            && !det.ignore_words.contains(&stem_low)
            && det.wf(layout).zipf(&stem_low) == 0.0
        {
            if let Some(sub) =
                suggest_minor_typo_inner(det, &keys[..keys.len() - 1], layout, prev_words, true)
            {
                let sub_core = strip_outer_punct(&sub.to_text, layout);
                let sub_low = if layout == Layout::Us {
                    sub_core.to_lowercase()
                } else {
                    sub_core.to_string()
                };
                if det.wf(layout).zipf(&sub_low) >= 4.0 && sub.to_text != stem_raw {
                    return Some(TypoDecision {
                        layout,
                        from_text: raw,
                        to_text: format!("{}-", sub.to_text),
                        kind: sub.kind,
                        reason: sub.reason,
                    });
                }
            }
        }
        return None;
    }

    let core = strip_outer_punct(&raw, layout);
    if core.is_empty() {
        return None;
    }
    let lead_len = raw.find(core).unwrap_or(0);
    let lead = &raw[..lead_len];
    let trail = &raw[lead_len + core.len()..];

    let core_chars: Vec<char> = core.chars().collect();
    let is_title = if layout == Layout::Us {
        let is_lower = core_chars.iter().all(|c| !c.is_alphabetic() || c.is_lowercase());
        let title = core_chars.len() >= 2
            && core_chars[0].is_uppercase()
            && core_chars[1..]
                .iter()
                .all(|c| !c.is_alphabetic() || c.is_lowercase());
        if !is_lower && !title {
            return None;
        }
        title
    } else {
        false
    };

    let lower = if layout == Layout::Us {
        core.to_lowercase()
    } else {
        core.to_string()
    };
    if det.ignore_words.contains(&lower)
        || det.ignore_words.contains(&raw.to_lowercase())
        || !is_valid_script(&lower, layout)
    {
        return None;
    }
    if lower.contains('"') {
        return None;
    }

    let wf = det.wf(layout);
    let lm = det.lm(layout);
    let engine = det.typo_engine(layout);

    // Internal apostrophe contractions (US only)
    if lower.contains('\'') {
        if layout == Layout::Us {
            if let Some(fixed_contr) = fix_en_contraction(&lower, wf) {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &fixed_contr,
                    "contraction",
                    format!("typo:contraction({lower}->{fixed_contr})"),
                );
            }
        }
        return None;
    }

    let chars: Vec<char> = lower.chars().collect();
    let clen = chars.len();
    if !(3..=22).contains(&clen) {
        return None;
    }

    // Preserve intentional 4+ trailing elongations ('noooo', 'חחחח')
    if clen >= 4
        && chars[clen - 1] == chars[clen - 2]
        && chars[clen - 2] == chars[clen - 3]
        && chars[clen - 3] == chars[clen - 4]
    {
        return None;
    }

    // Protect Hebrew acronyms typed without gershayim (e.g. 'שתפ' for 'שת"פ')
    if layout == Layout::Il && chars.iter().all(|&c| ('\u{05d0}'..='\u{05ea}').contains(&c)) {
        let mut with_ger = String::with_capacity(lower.len() + 1);
        for &c in &chars[..clen - 1] {
            with_ger.push(c);
        }
        with_ger.push('"');
        with_ger.push(chars[clen - 1]);
        if wf.zipf(&with_ger) >= 2.35 {
            return None;
        }
        if clen >= 4 && HEBREW_PROCLITIC_DOUBLES.contains(&chars[0]) {
            let mut stripped_ger = String::with_capacity(lower.len());
            for &c in &chars[1..clen - 1] {
                stripped_ger.push(c);
            }
            stripped_ger.push('"');
            stripped_ger.push(chars[clen - 1]);
            if wf.zipf(&stripped_ger) >= 2.6 {
                return None;
            }
        }
    }

    let cur_z = wf.zipf(&lower);
    let mut cur_lm_cache: Option<f32> = None;

    // 3-char English typos: swaps (`teh`->`the`, `cna`->`can`), omitted double (`lok`->`look`),
    // trailing adjacent graze (`myt`->`my`), internal adjacent graze (`mty`->`my`).
    if clen == 3 {
        if cur_z <= 3.1 {
            let mut best_swap: Option<(f32, String)> = None;
            for i in 0..2 {
                if chars[i] != chars[i + 1] {
                    let cand = splice_swap(&chars, i);
                    let cz = wf.zipf(&cand);
                    if cz >= 5.5 && cz >= cur_z + 2.8 {
                        if best_swap.as_ref().map_or(true, |(bz, _)| cz > *bz) {
                            best_swap = Some((cz, cand));
                        }
                    }
                }
            }
            if let Some((cz, cand)) = best_swap {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &cand,
                    "swap",
                    format!("typo:swap(z:{cur_z:.1}->{cz:.1})"),
                );
            }
        }
        if layout == Layout::Us && cur_z <= 3.35 {
            // 3-char missing double letter (`lok`->`look`, `wil`->`will`, `wel`->`well`)
            let mut dbl_cands: Vec<(f32, String)> = Vec::new();
            for i in 0..3 {
                let c = splice_insert(&chars, i, chars[i]);
                let zc = wf.zipf(&c);
                if zc >= 5.3 {
                    dbl_cands.push((zc, c));
                }
            }
            if !dbl_cands.is_empty() {
                dbl_cands.sort_by(|a, b| b.0.total_cmp(&a.0));
                let (best_dz, ref best_dc) = dbl_cands[0];
                if (dbl_cands.len() == 1 || (best_dz - dbl_cands[1].0) >= 1.3)
                    && (best_dz - cur_z) >= 2.65
                {
                    let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
                    let dlm = lm.mean_log_prob(best_dc) - cur_lm;
                    if dlm >= 0.95 {
                        return make_decision(
                            layout,
                            &raw,
                            lead,
                            core,
                            trail,
                            best_dc,
                            "omit",
                            format!("typo:omit(z:{cur_z:.1}->{best_dz:.1}, Δlm:{dlm:+.2})"),
                        );
                    }
                }
            }
        }
        if layout == Layout::Us
            && !is_title
            && cur_z <= 1.8
            && keys_adjacent(chars[2], chars[1], Layout::Us)
        {
            // 3-char trailing adjacent-key fat-finger on ultra-high-freq 2-char words (`myt`->`my`)
            let base2: String = chars[..2].iter().collect();
            let bz2 = wf.zipf(&base2);
            if bz2 >= 6.4 && (bz2 - cur_z) >= 4.5 {
                let d1: String = chars[1..].iter().collect();
                let d2: String = [chars[0], chars[2]].iter().collect();
                let other_max = wf.zipf(&d1).max(wf.zipf(&d2));
                if (bz2 - other_max) >= 1.2 {
                    let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
                    if cur_lm <= -3.30 {
                        let dlm2 = lm.mean_log_prob(&base2) - cur_lm;
                        if dlm2 >= 0.70 {
                            return make_decision(
                                layout,
                                &raw,
                                lead,
                                core,
                                trail,
                                &base2,
                                "insert",
                                format!("typo:insert(z:{cur_z:.1}->{bz2:.1}, Δlm:{dlm2:+.2})"),
                            );
                        }
                    }
                }
            }
        }
        if layout == Layout::Us
            && !is_title
            && cur_z <= 1.55
            && (keys_adjacent(chars[1], chars[0], Layout::Us)
                || keys_adjacent(chars[1], chars[2], Layout::Us))
        {
            // 3-char internal adjacent-key fat-finger on ultra-high-freq 2-char words (`mty`->`my`)
            let base2: String = [chars[0], chars[2]].iter().collect();
            let bz2 = wf.zipf(&base2);
            if bz2 >= 6.4 && (bz2 - cur_z) >= 4.5 {
                let d1: String = chars[..2].iter().collect();
                let d2: String = chars[1..].iter().collect();
                let other_max = wf.zipf(&d1).max(wf.zipf(&d2));
                if (bz2 - other_max) >= 1.2 {
                    let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
                    if cur_lm <= -4.20 {
                        let dlm2 = lm.mean_log_prob(&base2) - cur_lm;
                        if dlm2 >= 1.40 {
                            return make_decision(
                                layout,
                                &raw,
                                lead,
                                core,
                                trail,
                                &base2,
                                "insert",
                                format!("typo:insert(z:{cur_z:.1}->{bz2:.1}, Δlm:{dlm2:+.2})"),
                            );
                        }
                    }
                }
            }
        }
        return None;
    }

    // Hebrew sofit-error flags
    let he_internal_sofit = layout == Layout::Il && has_illegal_hebrew_sofit(&lower);
    let he_trailing_non_sofit =
        layout == Layout::Il && cur_z < 3.05 && has_trailing_non_sofit(&lower);
    let he_sofit_err = he_internal_sofit || he_trailing_non_sofit;

    // Protect established real words (with contextual real-word slip fallback)
    if cur_z >= 3.05 || (layout == Layout::Il && !he_sofit_err && cur_z >= 2.0) {
        if !prev_words.is_empty() {
            if let Some(ctx_dec) = try_context_real_word_fix(
                det, &raw, lead, core, trail, &lower, cur_z, layout, prev_words,
            ) {
                return Some(ctx_dec);
            }
        }
        return None;
    }

    // Lowercase dev/chat acronym swaps (`ptla`->`ptal`, `lgmt`->`lgtm`, `tdlr`->`tldr`)
    if layout == Layout::Us && !is_title {
        if let Some(ac) = en_lower_acronym_typo(&lower) {
            return make_decision(
                layout,
                &raw,
                lead,
                core,
                trail,
                ac,
                "swap",
                format!("typo:swap(acronym:{lower}->{ac})"),
            );
        }
    }

    // Fast leading-graze check: e.g. `dstill` -> `still`, `fdeels` -> `feels`
    if layout == Layout::Us && cur_z == 0.0 && clen >= 5 {
        if key_distance(chars[0], chars[1], layout) <= 1.45 {
            let tail: String = chars[1..].iter().collect();
            let tail_z = wf.zipf(&tail);
            if tail_z >= 4.5
                && !is_valid_morph_form(&lower, layout, &engine.index.word_to_zipf, true)
            {
                let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
                let tail_lm = lm.mean_log_prob(&tail);
                if tail_lm - cur_lm >= 0.45 {
                    return make_decision(
                        layout,
                        &raw,
                        lead,
                        core,
                        trail,
                        &tail,
                        "insert",
                        format!("typo:lead-graze(z:0.0->{tail_z:.1}, Δlm:{:+.2})", tail_lm - cur_lm),
                    );
                }
            }
        }
    }

    let (split_z, _, _) = best_missing_space_split(&lower, &engine.index.word_to_zipf);
    let comp_z = compound_zipf(&lower, layout, wf);

    // -----------------------------------------------------------------------
    // Build exact 1-edit candidate sets: repetition, adjacent swap, omission,
    // and keyboard-adjacent insertion (matching Python `suggest_minor_typo`).
    // -----------------------------------------------------------------------
    let mut cands_rep: FxHashSet<String> = FxHashSet::default();
    let mut cands_swap: FxHashSet<String> = FxHashSet::default();
    for i in 0..clen - 1 {
        if chars[i] == chars[i + 1] {
            // Protect 2-char Hebrew proclitic doubling at word start ('ממחשב', 'ששלחתי')
            if layout == Layout::Il
                && i == 0
                && HEBREW_PROCLITIC_DOUBLES.contains(&chars[0])
                && (clen < 3 || chars[2] != chars[0])
            {
                continue;
            }
            cands_rep.insert(splice_delete(&chars, i));
        } else {
            cands_swap.insert(splice_swap(&chars, i));
        }
    }
    cands_rep.remove(&lower);
    cands_swap.remove(&lower);

    let mut cands_omit: FxHashSet<String> = FxHashSet::default();
    if clen >= 4 && cur_z <= 2.2 {
        let alpha = alphabet_chars(layout);
        for i in 0..=clen {
            for ch in alpha.chars() {
                cands_omit.insert(splice_insert(&chars, i, ch));
            }
        }
        cands_omit.remove(&lower);
    }

    let mut cands_ins: FxHashSet<String> = FxHashSet::default();
    let mut cands_ins_long: FxHashSet<String> = FxHashSet::default();
    if (clen >= 5 || (layout == Layout::Il && (clen == 4 || he_internal_sofit))) && cur_z == 0.0 {
        for i in 1..clen {
            if layout == Layout::Us && i == clen - 1 && chars[i] == 's' {
                continue;
            }
            let adj_left = keys_adjacent(chars[i], chars[i - 1], layout);
            let adj_right = (i + 1 < clen) && keys_adjacent(chars[i], chars[i + 1], layout);
            let c = splice_delete(&chars, i);
            if c == lower {
                continue;
            }
            if adj_left || adj_right {
                if !cands_rep.contains(&c) && !cands_swap.contains(&c) {
                    cands_ins.insert(c);
                }
            } else if (layout == Layout::Us || he_internal_sofit)
                && clen >= 8
                && i >= 1
                && i < clen - 1
            {
                if !cands_rep.contains(&c) && !cands_swap.contains(&c) && !cands_ins.contains(&c) {
                    cands_ins_long.insert(c);
                }
            }
        }
    }

    // -----------------------------------------------------------------------
    // Stage 1: Repetition & Adjacent Swap (highest precision)
    // -----------------------------------------------------------------------
    let has_triple = (0..clen.saturating_sub(2))
        .any(|i| chars[i] == chars[i + 1] && chars[i + 1] == chars[i + 2]);
    let triple_ok = has_triple && cur_z <= 1.6;

    let mut min_z_rs: f32 = if clen >= 8 && cur_z == 0.0 {
        2.4
    } else if clen == 7 && cur_z == 0.0 {
        2.95
    } else if layout == Layout::Us && cur_z == 0.0 && clen == 4 {
        5.0
    } else if layout == Layout::Us && cur_z == 0.0 && clen == 5 {
        4.7
    } else {
        3.5
    };
    let mut min_z_over_rs: f32 = 2.6;
    let mut min_dlm_rs: f32 = if cur_z == 0.0 || triple_ok {
        if layout == Layout::Us && cur_z == 0.0 && !has_triple && clen == 4 {
            1.00
        } else if layout == Layout::Us && cur_z == 0.0 && !has_triple && clen == 5 {
            0.48
        } else {
            (0.70 / clen as f32).max(0.08)
        }
    } else {
        0.45
    };

    let us_attested_short = layout == Layout::Us && cur_z > 0.0 && !triple_ok && clen <= 6;
    if layout == Layout::Us && cur_z > 0.0 && !triple_ok {
        if clen <= 6 {
            min_z_rs = min_z_rs.max(6.0);
            min_z_over_rs = min_z_over_rs.max(4.0);
            min_dlm_rs = min_dlm_rs.max(1.35);
        } else {
            min_z_rs = min_z_rs.max(4.7);
            min_z_over_rs = min_z_over_rs.max(3.5);
            min_dlm_rs = min_dlm_rs.max(0.50);
        }
    }
    if layout == Layout::Il && !he_sofit_err {
        min_z_rs = min_z_rs.max(3.7);
        min_dlm_rs = min_dlm_rs.max(if cur_z == 0.0 { 0.38 } else { 0.50 });
    }

    let mut cands_rs: FxHashSet<String> = cands_rep.union(&cands_swap).cloned().collect();
    // Filter out US/UK spelling twins from all candidate pools
    cands_rs.retain(|c| !is_us_uk_spelling_twin(&lower, c));

    // Guard valid compounds (e.g. 'tailscale') when cur_z == 0.0 and split_z >= 4.4
    let is_strong_compound = cur_z == 0.0 && split_z >= 4.4;
    let is_morph = is_valid_morph_form(&lower, layout, &engine.index.word_to_zipf, false);

    if !is_strong_compound && !is_morph {
        if let Some((best, bz, dlm)) = pick_best(
            &cands_rs,
            &lower,
            cur_z,
            &mut cur_lm_cache,
            wf,
            lm,
            min_z_rs,
            1.0,
            min_z_over_rs,
            min_dlm_rs,
            None,
        ) {
            let kind = if cands_rep.contains(&best) {
                "repeat"
            } else {
                "swap"
            };
            // Ambiguous 4-char US rollover abstention (`fomr` -> `form` vs `from`)
            let mut ambiguous_4 = false;
            if layout == Layout::Us && clen == 4 && cur_z == 0.0 && kind == "swap" {
                let mut tau2_best_z = 0.0f32;
                for ia in 0..3 {
                    if chars[ia] == chars[ia + 1] {
                        continue;
                    }
                    let mut s1 = chars.clone();
                    s1.swap(ia, ia + 1);
                    for ja in 0..3 {
                        if s1[ja] == s1[ja + 1] {
                            continue;
                        }
                        let c2 = splice_swap(&s1, ja);
                        if c2 != lower && !cands_swap.contains(&c2) {
                            tau2_best_z = tau2_best_z.max(wf.zipf(&c2));
                        }
                    }
                }
                if (tau2_best_z >= 5.0 && tau2_best_z >= bz - 1.0) || tau2_best_z >= bz {
                    ambiguous_4 = true;
                }
            }
            if !ambiguous_4 {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &best,
                    kind,
                    format!("typo:{kind}(z:{cur_z:.1}->{bz:.1}, Δlm:{dlm:+.2})"),
                );
            }
            return None;
        }
    }

    if layout == Layout::Us && !is_strong_compound && cur_z == 0.0 && clen >= 5 && !cands_swap.is_empty() {
        // High-frequency adjacent swap (`z >= 5.0`, `dlm >= 0.25`) even when `dlm < 0.48` or an
        // opposite-hand substitution rival exists (e.g. `dialy` -> `daily`, where `l`->`r` `diary`
        // is not a plausible physical slip).
        if let Some((best, bz, dlm)) = pick_best(
            &cands_swap,
            &lower,
            cur_z,
            &mut cur_lm_cache,
            wf,
            lm,
            5.0,
            1.0,
            3.0,
            0.25,
            None,
        ) {
            let rival_floor = (bz - 1.0).max(3.5);
            let has_plausible_rival = cands_rep
                .iter()
                .chain(cands_swap.iter())
                .chain(cands_omit.iter())
                .any(|c| c != &best && c != &lower && wf.zipf(c) >= rival_floor);
            if !has_plausible_rival {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &best,
                    "swap",
                    format!("typo:swap(hi-freq, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                );
            }
        }
    }

    // Hebrew len >= 8 OOV adjacent-swap tier (e.g. `האיורניה` -> `האירוניה`; protects `רולונטיים` via dlm >= 0.30)
    if layout == Layout::Il && cur_z == 0.0 && clen >= 8 && !is_morph && !cands_swap.is_empty() {
        let picked = pick_best(
            &cands_swap,
            &lower,
            cur_z,
            &mut cur_lm_cache,
            wf,
            lm,
            3.0,
            1.0,
            2.6,
            0.45,
            None,
        )
        .or_else(|| {
            pick_best(
                &cands_swap,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                3.5,
                1.0,
                2.6,
                0.30,
                None,
            )
        });
        if let Some((best, bz, dlm)) = picked {
            return make_decision(
                layout,
                &raw,
                lead,
                core,
                trail,
                &best,
                "swap",
                format!("typo:swap(il8, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
            );
        }
    }

    // US len == 5 OOV swap medium-frequency tier (`toekn`->`token`; protects `qutoa` via z>=3.6 & dlm>=0.85)
    if layout == Layout::Us && cur_z == 0.0 && clen == 5 && !is_morph && !cands_swap.is_empty() {
        let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
        if cur_lm <= -3.00 {
            if let Some((best, bz, dlm)) = pick_best(
                &cands_swap,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                3.6,
                1.0,
                2.6,
                0.85,
                None,
            ) {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &best,
                    "swap",
                    format!("typo:swap(us5, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                );
            }
        }
    }

    // US len >= 6 OOV swap tiers (`bootstrapepd`->`bootstrapped`, `stravation`->`starvation`,
    // `supermacist`->`supremacist`; protects `sceens` via cur_lm <= -2.50 / len >= 9)
    if layout == Layout::Us && cur_z == 0.0 && clen >= 6 && !is_morph && !cands_swap.is_empty() {
        let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
        if cur_lm <= -2.50 {
            if let Some((best, bz, dlm)) = pick_best(
                &cands_swap,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                3.6,
                1.2,
                3.0,
                -0.50,
                None,
            ) {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &best,
                    "swap",
                    format!("typo:swap(us6+, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                );
            }
        }
        if !is_title && clen >= 9 && cur_lm <= -2.50 && comp_z < 3.0 {
            // 9+ char lowercase OOV swap into lower-frequency word (`bootstrapepd` -> `bootstrapped`)
            if let Some((best, bz, dlm)) = pick_best(
                &cands_swap,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                1.7,
                1.0,
                1.7,
                0.60,
                Some(-2.10),
            ) {
                let other_z = cands_swap
                    .iter()
                    .filter(|c| c.as_str() != best.as_str())
                    .map(|c| wf.zipf(c))
                    .fold(0.0f32, f32::max);
                if bz - other_z >= 1.0 {
                    return make_decision(
                        layout,
                        &raw,
                        lead,
                        core,
                        trail,
                        &best,
                        "swap",
                        format!("typo:swap(us9, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                    );
                }
            }
        }
        if !is_title && clen >= 9 && comp_z < 3.0 {
            // 9+ char lowercase OOV swap where swapped onset scores slightly smoother (`stravation` -> `starvation`)
            if let Some((best, bz, dlm)) = pick_best(
                &cands_swap,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                3.4,
                1.5,
                3.0,
                -0.35,
                Some(-1.80),
            ) {
                let other_z = cands_swap
                    .iter()
                    .filter(|c| c.as_str() != best.as_str())
                    .map(|c| wf.zipf(c))
                    .fold(0.0f32, f32::max);
                if bz - other_z >= 1.5 {
                    return make_decision(
                        layout,
                        &raw,
                        lead,
                        core,
                        trail,
                        &best,
                        "swap",
                        format!("typo:swap(us9b, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                    );
                }
            }
        }
        if !is_title && clen >= 10 && cur_lm <= -1.95 && split_z < 3.0 {
            // 10+ char lowercase OOV swap with flat Δlm (`supermacist` -> `supremacist`)
            if let Some((best, bz, dlm)) = pick_best(
                &cands_swap,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                3.0,
                1.0,
                2.6,
                -0.05,
                None,
            ) {
                let rival_floor = (bz - 1.3).max(2.0);
                let mut has_rival = false;
                for c in cands_rep.iter().chain(cands_omit.iter()) {
                    if c != &best && wf.zipf(c) >= rival_floor {
                        has_rival = true;
                        break;
                    }
                }
                if !has_rival {
                    for k in 0..clen {
                        let d = splice_delete(&chars, k);
                        if d != best && wf.zipf(&d) >= rival_floor {
                            has_rival = true;
                            break;
                        }
                    }
                }
                if !has_rival {
                    return make_decision(
                        layout,
                        &raw,
                        lead,
                        core,
                        trail,
                        &best,
                        "swap",
                        format!("typo:swap(us10, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                    );
                }
            }
        }
    }

    // US len == 4 attested lowercase swap tiers (`godo` -> `good`, `liek` -> `like`, `tiem` -> `time`)
    if us_attested_short && !is_title && clen == 4 && !cands_swap.is_empty() {
        let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
        let picked = pick_best(
            &cands_swap,
            &lower,
            cur_z,
            &mut cur_lm_cache,
            wf,
            lm,
            6.2,
            1.5,
            4.2,
            0.80,
            Some(-1.75),
        )
        .or_else(|| {
            if cur_z <= 1.70 && cur_lm <= -2.75 {
                pick_best(
                    &cands_swap,
                    &lower,
                    cur_z,
                    &mut cur_lm_cache,
                    wf,
                    lm,
                    5.9,
                    1.5,
                    4.4,
                    0.45,
                    Some(-2.35),
                )
            } else {
                None
            }
        })
        .or_else(|| {
            if cur_z <= 1.85 && cur_lm <= -2.60 {
                pick_best(
                    &cands_swap,
                    &lower,
                    cur_z,
                    &mut cur_lm_cache,
                    wf,
                    lm,
                    6.05,
                    1.5,
                    4.2,
                    0.70,
                    Some(-1.95),
                )
            } else {
                None
            }
        });
        if let Some((best, bz, dlm)) = picked {
            return make_decision(
                layout,
                &raw,
                lead,
                core,
                trail,
                &best,
                "swap",
                format!("typo:swap(us4-att, z:{cur_z:.1}->{bz:.1}, Δlm:{dlm:+.2})"),
            );
        }
    }

    // -----------------------------------------------------------------------
    // Stage 2: Single-char Omission (`secrtion`->`secretion`, `incoing`->`incoming`,
    // `autnomously`->`autonomously`, `unque`->`unique`, `beter`->`better`)
    // -----------------------------------------------------------------------
    if !cands_omit.is_empty() && !is_strong_compound && !is_morph {
        let min_z_omit: f32 = if layout == Layout::Il {
            if clen >= 7 {
                4.2
            } else {
                4.9
            }
        } else if clen >= 8 && cur_z == 0.0 {
            3.1
        } else if clen == 7 && cur_z == 0.0 {
            3.5
        } else if clen == 6 && cur_z == 0.0 {
            4.3
        } else if clen == 5 && cur_z == 0.0 {
            4.8
        } else {
            5.8
        };
        let min_dlm_omit: f32 = if cur_z == 0.0 {
            if clen >= 7 {
                (0.90 / clen as f32).max(0.10)
            } else if clen == 6 {
                0.35
            } else {
                0.45
            }
        } else {
            0.55
        };
        let min_z_over_omit: f32 = if cur_z > 0.0 { 3.5 } else { 2.8 };

        if let Some((best, bz, dlm)) = pick_best(
            &cands_omit,
            &lower,
            cur_z,
            &mut cur_lm_cache,
            wf,
            lm,
            min_z_omit,
            1.3,
            min_z_over_omit,
            min_dlm_omit,
            None,
        ) {
            let rival_rs_z = cands_rs
                .iter()
                .map(|rc| wf.zipf(rc))
                .fold(0.0f32, f32::max);
            if rival_rs_z < (bz - 0.5).max(3.5) {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &best,
                    "omit",
                    format!("typo:omit(z:{cur_z:.1}->{bz:.1}, Δlm:{dlm:+.2})"),
                );
            }
        }

        // US len >= 10 deep-internal omission (`autnomously` -> `autonomously`)
        if layout == Layout::Us && !is_title && cur_z == 0.0 && clen >= 10 && split_z < 3.0 {
            let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
            if cur_lm <= -1.95 {
                let tail3: String = chars[clen - 3..].iter().collect();
                let deep10: FxHashSet<String> = cands_omit
                    .iter()
                    .filter(|c| c.starts_with(chars[0]) && c.ends_with(&tail3))
                    .cloned()
                    .collect();
                if let Some((best, bz, dlm)) = pick_best(
                    &deep10,
                    &lower,
                    cur_z,
                    &mut cur_lm_cache,
                    wf,
                    lm,
                    2.5,
                    1.3,
                    2.5,
                    0.25,
                    None,
                ) {
                    let rival_floor = (bz - 1.3).max(1.5);
                    if !has_dl1_rival(
                        &chars, &lower, &best, rival_floor, &cands_rep, &cands_swap, &cands_omit,
                        layout, wf,
                    ) {
                        return make_decision(
                            layout,
                            &raw,
                            lead,
                            core,
                            trail,
                            &best,
                            "omit",
                            format!("typo:omit(deep10, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                        );
                    }
                }
            }
        }

        // US len == 5 lowercase internal omission (`unque` -> `unique`)
        if layout == Layout::Us
            && !is_title
            && cur_z == 0.0
            && clen == 5
            && comp_z < 3.0
            && !(chars[4] == 's' && wf.zipf(&lower[..lower.len() - 1]) >= 2.0)
        {
            let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
            if cur_lm <= -2.30 {
                let int5: FxHashSet<String> = cands_omit
                    .iter()
                    .filter(|c| c.starts_with(chars[0]) && c.ends_with(chars[4]))
                    .cloned()
                    .collect();
                if let Some((best, bz, dlm)) = pick_best(
                    &int5,
                    &lower,
                    cur_z,
                    &mut cur_lm_cache,
                    wf,
                    lm,
                    4.70,
                    1.5,
                    2.8,
                    0.45,
                    Some(-2.10),
                ) {
                    let rival_floor = (bz - 1.3).max(2.5);
                    if !has_dl1_rival(
                        &chars, &lower, &best, rival_floor, &cands_rep, &cands_swap, &cands_omit,
                        layout, wf,
                    ) {
                        return make_decision(
                            layout,
                            &raw,
                            lead,
                            core,
                            trail,
                            &best,
                            "omit",
                            format!("typo:omit(int5, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                        );
                    }
                }
            }
        }
    }

    // -----------------------------------------------------------------------
    // Stage 3: Single-char Insertion (`תכעסבי`->`תכעסי`, `prioroitized`->`prioritized`,
    // `winrdow`->`window`, `somethinge`->`something`, `whajt`->`what`,
    // `verificable`->`verifiable`)
    // -----------------------------------------------------------------------
    if layout == Layout::Il && cur_z == 0.0 && !cands_ins.is_empty() && !is_morph {
        let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
        // Deep-internal (i in 2..clen-1) adjacent-key fat-finger on severely garbled 6+ char Hebrew
        if clen >= 6 && cur_lm <= -3.75 {
            let mut il_deep: FxHashSet<String> = FxHashSet::default();
            for i in 2..clen - 1 {
                if keys_adjacent(chars[i], chars[i - 1], layout)
                    || keys_adjacent(chars[i], chars[i + 1], layout)
                {
                    let c = splice_delete(&chars, i);
                    if cands_ins.contains(&c) {
                        il_deep.insert(c);
                    }
                }
            }
            if let Some((best, bz, dlm)) = pick_best(
                &il_deep,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                3.0,
                1.3,
                3.0,
                0.35,
                None,
            ) {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &best,
                    "insert",
                    format!("typo:insert(il-deep, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                );
            }
        }
    }

    if layout == Layout::Us && cur_z == 0.0 && !cands_ins.is_empty() && !is_strong_compound && !is_morph {
        let min_z_ins: f32 = if clen >= 8 {
            2.9
        } else if clen == 7 {
            2.95
        } else if clen == 5 {
            5.0
        } else {
            3.8
        };
        let min_dlm_ins: f32 = if clen == 7 {
            0.28
        } else {
            (0.90 / clen as f32).max(0.10)
        };
        if let Some((best, bz, dlm)) = pick_best(
            &cands_ins,
            &lower,
            cur_z,
            &mut cur_lm_cache,
            wf,
            lm,
            min_z_ins,
            1.3,
            3.0,
            min_dlm_ins,
            None,
        ) {
            return make_decision(
                layout,
                &raw,
                lead,
                core,
                trail,
                &best,
                "insert",
                format!("typo:insert(z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
            );
        }

        // 10+ char lowercase OOV English adjacent-key insertion (`prioroitized` -> `prioritized`)
        if !is_title && clen >= 10 && split_z < 3.0 {
            let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
            if cur_lm <= -2.15 {
                if let Some((best, bz, dlm)) = pick_best(
                    &cands_ins,
                    &lower,
                    cur_z,
                    &mut cur_lm_cache,
                    wf,
                    lm,
                    2.7,
                    1.5,
                    3.0,
                    0.35,
                    Some(-2.00),
                ) {
                    let other_z = (0..clen)
                        .map(|j| splice_delete(&chars, j))
                        .filter(|c| c != &best)
                        .map(|c| wf.zipf(&c))
                        .fold(0.0f32, f32::max);
                    if bz - other_z >= 1.5 {
                        return make_decision(
                            layout,
                            &raw,
                            lead,
                            core,
                            trail,
                            &best,
                            "insert",
                            format!("typo:insert(us10, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                        );
                    }
                }
            }
        }
    }

    // Long 8+ char lowercase strictly-OOV non-adjacent stray trailing letter (`somethinge` -> `something`)
    if layout == Layout::Us
        && !is_title
        && cur_z == 0.0
        && clen >= 8
        && !is_morph
        && split_z < 3.5
        && chars[clen - 1] != chars[clen - 2]
        && !matches!(chars[clen - 1], 's' | 'u' | 'a' | 'i' | 'o' | 'n' | 'y' | 'm' | 'z')
        && !keys_adjacent(chars[clen - 1], chars[clen - 2], Layout::Us)
    {
        let stem_tr: String = chars[..clen - 1].iter().collect();
        let bz_tr = wf.zipf(&stem_tr);
        if bz_tr >= 5.25 && !det.ignore_words.contains(&stem_tr) {
            let other_del_z = (0..clen - 1)
                .map(|j| wf.zipf(&splice_delete(&chars, j)))
                .fold(0.0f32, f32::max);
            let adj_sub_z = alphabet_chars(Layout::Us)
                .chars()
                .filter(|&c| keys_adjacent(c, chars[clen - 1], Layout::Us))
                .map(|c| wf.zipf(&format!("{stem_tr}{c}")))
                .fold(0.0f32, f32::max);
            if (bz_tr - other_del_z) >= 1.3 && (bz_tr - adj_sub_z) >= 1.3 {
                let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
                if cur_lm <= -1.80 {
                    let best_lm = lm.mean_log_prob(&stem_tr);
                    let dlm = best_lm - cur_lm;
                    if best_lm >= -1.90 && dlm >= 0.48 {
                        return make_decision(
                            layout,
                            &raw,
                            lead,
                            core,
                            trail,
                            &stem_tr,
                            "insert",
                            format!("typo:insert(trail, z:0.0->{bz_tr:.1}, Δlm:{dlm:+.2})"),
                        );
                    }
                }
            }
        }
    }

    // Long 8+ char internal non-adjacent insertion (`cands_ins_long`)
    if !cands_ins_long.is_empty() && !is_strong_compound && !is_morph {
        if let Some((best, bz, dlm)) = pick_best(
            &cands_ins_long,
            &lower,
            cur_z,
            &mut cur_lm_cache,
            wf,
            lm,
            2.9,
            1.3,
            3.0,
            (1.50 / clen as f32).max(0.10),
            None,
        ) {
            return make_decision(
                layout,
                &raw,
                lead,
                core,
                trail,
                &best,
                "insert",
                format!("typo:insert(long, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
            );
        }
    }

    // Productive `-ficable` -> `-fiable` orthographic interference (`verificable` -> `verifiable`,
    // `modificable` -> `modifiable`, `justificable` -> `justifiable`, `certificable` -> `certifiable`)
    if layout == Layout::Us
        && !is_title
        && cur_z == 0.0
        && clen >= 9
        && lower.ends_with("ficable")
    {
        let cand = format!("{}fiable", &lower[..lower.len() - 7]);
        let bz = wf.zipf(&cand);
        if bz >= 2.5
            && !has_dl1_rival(
                &chars, &lower, &cand, (bz - 1.0).max(2.0), &cands_rep, &cands_swap, &cands_omit,
                layout, wf,
            )
        {
            let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
            let dlm = lm.mean_log_prob(&cand) - cur_lm;
            return make_decision(
                layout,
                &raw,
                lead,
                core,
                trail,
                &cand,
                "spell",
                format!("typo:spell(ficable, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
            );
        }
    }

    // Silent-e + `-ing` retention (`updateing` -> `updating`, `makeing` -> `making`, `useing` -> `using`).
    // `cur_z < 2.2 && (bz - cur_z) >= 2.8` catches web-noise typos like `makeing` while protecting real
    // `-eing` words (`being`, `seeing`, `agreeing`, `freeing`, `queueing`).
    if layout == Layout::Us
        && !is_title
        && cur_z < 2.2
        && clen >= 6
        && lower.ends_with("eing")
    {
        let stem_e = &lower[..lower.len() - 3];
        let cand = format!("{}ing", &lower[..lower.len() - 4]);
        let bz = wf.zipf(&cand);
        if wf.zipf(stem_e) >= 3.5
            && bz >= 3.5
            && (bz - cur_z) >= 2.8
            && !has_dl1_rival(
                &chars, &lower, &cand, (bz - 1.0).max(2.5), &cands_rep, &cands_swap, &cands_omit,
                layout, wf,
            )
        {
            let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
            let dlm = lm.mean_log_prob(&cand) - cur_lm;
            return make_decision(
                layout,
                &raw,
                lead,
                core,
                trail,
                &cand,
                "spell",
                format!("typo:spell(silent-e-ing, z:{cur_z:.1}->{bz:.1}, Δlm:{dlm:+.2})"),
            );
        }
    }

    // Lowercase 5-char internal single-char insertion into ultra-high-freq 4-char word (`whajt` -> `what`)
    if layout == Layout::Us && !is_title && clen == 5 && cur_z < 2.6 && !is_morph {
        let mut cands_ins5: FxHashSet<String> = FxHashSet::default();
        for i in 1..4 {
            cands_ins5.insert(splice_delete(&chars, i));
        }
        cands_ins5.remove(&lower);
        let picked = pick_best(
            &cands_ins5,
            &lower,
            cur_z,
            &mut cur_lm_cache,
            wf,
            lm,
            6.5,
            1.3,
            3.9,
            0.40,
            None,
        )
        .or_else(|| {
            if cur_z == 0.0 {
                let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
                if cur_lm <= -3.50 {
                    return pick_best(
                        &cands_ins5,
                        &lower,
                        cur_z,
                        &mut cur_lm_cache,
                        wf,
                        lm,
                        6.0,
                        1.3,
                        6.0,
                        1.50,
                        None,
                    );
                }
            }
            None
        });
        if let Some((best, bz, dlm)) = picked {
            return make_decision(
                layout,
                &raw,
                lead,
                core,
                trail,
                &best,
                "insert",
                format!("typo:insert(ins5, z:{cur_z:.1}->{bz:.1}, Δlm:{dlm:+.2})"),
            );
        }
    }

    // -----------------------------------------------------------------------
    // Stage 4: Multi-edit / Rollover / Shifted-Double / Anchored Swap+Omit
    // -----------------------------------------------------------------------

    // Shifted-double typo on strictly-OOV 6+ char US words (`xxy` <-> `xyy` across adjacent keys,
    // e.g. `proceeses` -> `processes`, `scrool` -> `scroll`, `strret` -> `street`)
    if layout == Layout::Us && cur_z == 0.0 && clen >= 6 && !is_morph {
        let mut sd_cands: Vec<(f32, String)> = Vec::new();
        for i in 0..clen - 2 {
            let (a, b, c) = (chars[i], chars[i + 1], chars[i + 2]);
            let cand_opt = if a == b && b != c && keys_adjacent(a, c, Layout::Us) {
                let mut v = chars.clone();
                v[i + 1] = c;
                Some(v.into_iter().collect::<String>())
            } else if a != b && b == c && keys_adjacent(a, b, Layout::Us) {
                let mut v = chars.clone();
                v[i + 1] = a;
                Some(v.into_iter().collect::<String>())
            } else {
                None
            };
            if let Some(cand) = cand_opt {
                let z = wf.zipf(&cand);
                if z >= 3.5 && !sd_cands.iter().any(|(_, s)| s == &cand) {
                    sd_cands.push((z, cand));
                }
            }
        }
        if !sd_cands.is_empty() {
            sd_cands.sort_by(|a, b| b.0.total_cmp(&a.0));
            let (bz, ref best) = sd_cands[0];
            if sd_cands.len() == 1 || (bz - sd_cands[1].0) >= 1.0 {
                let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
                let best_lm = lm.mean_log_prob(best);
                if best_lm >= -2.30 {
                    return make_decision(
                        layout,
                        &raw,
                        lead,
                        core,
                        trail,
                        best,
                        "sub",
                        format!("typo:sub(shifted-dbl, z:0.0->{bz:.1}, Δlm:{:+.2})", best_lm - cur_lm),
                    );
                }
            }
        }
    }

    // 3-char cyclic rotation (`abc` -> `bca`/`cab`, e.g. `btho` -> `both`)
    if layout == Layout::Us && cur_z == 0.0 && clen >= 4 && !is_morph {
        let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
        if clen <= 6 && cur_lm <= -3.10 {
            let mut rot3: FxHashSet<String> = FxHashSet::default();
            for i in 1..clen - 2 {
                let (a, b, c) = (chars[i], chars[i + 1], chars[i + 2]);
                for perm in [[b, c, a], [c, a, b]] {
                    let mut s: String = chars[..i].iter().collect();
                    s.extend(perm);
                    s.extend(&chars[i + 3..]);
                    if s != lower {
                        rot3.insert(s);
                    }
                }
            }
            if let Some((best, bz, dlm)) = pick_best(
                &rot3,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                4.8,
                1.2,
                3.0,
                1.35,
                Some(-2.30),
            ) {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &best,
                    "rollover",
                    format!("typo:rollover(rot3, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                );
            }
        }
    }

    // 3-char reversal (`abc` -> `cba`, e.g. `ohsuld` -> `should`)
    if layout == Layout::Us && !is_title && cur_z == 0.0 && clen >= 5 && !is_morph && split_z < 3.3 {
        let mut rev3: FxHashSet<String> = FxHashSet::default();
        for i in 0..clen - 2 {
            if chars[i] != chars[i + 2] {
                let mut s: String = chars[..i].iter().collect();
                s.push(chars[i + 2]);
                s.push(chars[i + 1]);
                s.push(chars[i]);
                s.extend(&chars[i + 3..]);
                if s != lower {
                    rev3.insert(s);
                }
            }
        }
        let (min_z, min_dlm, min_blm, max_clm) = if clen == 5 {
            (5.2f32, 1.40f32, -2.00f32, -3.50f32)
        } else if clen == 6 {
            (4.5, 1.10, -2.10, -3.15)
        } else {
            (4.5, 0.95, -2.10, -2.95)
        };
        let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
        if cur_lm <= max_clm {
            if let Some((best, bz, dlm)) = pick_best(
                &rev3,
                &lower,
                cur_z,
                &mut cur_lm_cache,
                wf,
                lm,
                min_z,
                1.2,
                min_z,
                min_dlm,
                Some(min_blm),
            ) {
                if !has_dl1_rival(
                    &chars, &lower, &best, 2.5, &cands_rep, &cands_swap, &cands_omit, layout, wf,
                ) {
                    return make_decision(
                        layout,
                        &raw,
                        lead,
                        core,
                        trail,
                        &best,
                        "rollover",
                        format!("typo:rollover(rev3, z:0.0->{bz:.1}, Δlm:{dlm:+.2})"),
                    );
                }
            }
        }
    }

    // Anchored internal adjacent-swap + 1-char omission for 6+ char strictly-OOV lowercase US words
    // with collapsed word-ending phonotactics (e.g. `referh` -> `refresh`, `agasnt` -> `against`)
    if layout == Layout::Us
        && !is_title
        && cur_z == 0.0
        && clen >= 6
        && !is_morph
        && split_z < 3.0
        && !cands_swap.is_empty()
    {
        let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
        if cur_lm <= -2.75 {
            let prefix_no_last: String = chars[..clen - 1].iter().collect();
            let cur_end2 = (clen + 1) as f32 * cur_lm
                - (clen - 1) as f32 * lm.prefix_mean_log_prob(&prefix_no_last);
            if cur_end2 <= -9.50 {
                let prefix3: String = chars[..3].iter().collect();
                let last_ch = chars[clen - 1];
                let retrieved = engine.retrieve_and_align(&lower, 32);
                let mut scored_so: Vec<(f32, f32, f32, String)> = Vec::new();
                let mut all_scores: Vec<(String, f32)> = Vec::new();
                for (cand, z, _) in retrieved {
                    if cand.chars().count() == clen + 1
                        && cand.starts_with(&prefix3)
                        && cand.ends_with(last_ch)
                        && dl_le(&lower, &cand, 2) == 2
                        && cands_swap.iter().any(|sw| is_subseq(sw, &cand))
                    {
                        let clm = lm.mean_log_prob(&cand);
                        let dlm = clm - cur_lm;
                        let sc = clm + 0.72 * z;
                        all_scores.push((cand.clone(), sc));
                        let c_chars: Vec<char> = cand.chars().collect();
                        let c_pre: String = c_chars[..clen].iter().collect();
                        let tgt_end2 = (clen + 2) as f32 * clm
                            - clen as f32 * lm.prefix_mean_log_prob(&c_pre);
                        if clm >= -2.35
                            && dlm >= 0.50
                            && tgt_end2 >= -6.50
                            && (tgt_end2 - cur_end2) >= 3.0
                        {
                            scored_so.push((sc, z, dlm, cand));
                        }
                    }
                }
                if !scored_so.is_empty() {
                    scored_so.sort_by(|a, b| b.0.total_cmp(&a.0));
                    let (best_sc, best_z, dlm_so, ref best_so) = scored_so[0];
                    let margin_ok = all_scores
                        .iter()
                        .all(|(c2, sc2)| c2 == best_so || (best_sc - sc2) >= 0.50);
                    // Guard against plausible DL=1 rivals (excluding non-adjacent trailing deletions like `refer` for `referh`)
                    let mut has_plausible_dl1 = false;
                    for c in cands_rep.iter().chain(cands_swap.iter()).chain(cands_omit.iter()) {
                        if wf.zipf(c) >= 2.5 {
                            has_plausible_dl1 = true;
                            break;
                        }
                    }
                    if !has_plausible_dl1 {
                        for c in &cands_ins {
                            if wf.zipf(c) >= 2.5 {
                                has_plausible_dl1 = true;
                                break;
                            }
                        }
                    }
                    if margin_ok && !has_plausible_dl1 {
                        return make_decision(
                            layout,
                            &raw,
                            lead,
                            core,
                            trail,
                            best_so,
                            "edit2",
                            format!("typo:edit2(swap+omit, z:0.0->{best_z:.1}, Δlm:{dlm_so:+.2})"),
                        );
                    }
                }
            }
        }
    }

    // -----------------------------------------------------------------------
    // Stage 5: Generalized Learned Neural TypoMLP + High-Confidence 1-Edit
    //          (handles DL=1..4 like `usbortiidnate`, `אופטעימיזציה`, `להםיץ`,
    //           `beter` -> `better`, `characteristcs` -> `characteristics`)
    // -----------------------------------------------------------------------
    let pred = engine.predict(&lower, cur_z, lm, 16)?;
    let scorer = engine.scorer.as_ref()?;
    if is_us_uk_spelling_twin(&lower, &pred.target) {
        return None;
    }
    if is_morph && pred.prob < 0.985 {
        return None;
    }
    if split_z >= 4.4 && pred.prob < 0.98 {
        return None;
    }

    let threshold = scorer.threshold.max(0.82);
    let cur_lm = *cur_lm_cache.get_or_insert_with(|| lm.mean_log_prob(&lower));
    let tgt_lm = lm.mean_log_prob(&pred.target);
    let delta_lm = tgt_lm - cur_lm;
    let first_match = lower.chars().next() == pred.target.chars().next();
    let strong_oov_1edit = cur_z == 0.0
        && first_match
        && pred.align.dl_ops == 1
        && pred.align.cost <= 0.85
        && pred.target_zipf >= 4.0
        && delta_lm >= 0.65
        && pred.prob >= 0.65
        && pred.runner_up_align.map_or(true, |r| {
            r.cost >= pred.align.cost + 0.30 || pred.target_zipf >= pred.runner_up_zipf + 1.5
        });
    let strong_oov_swap_or_double = cur_z == 0.0
        && first_match
        && pred.align.cost <= 0.90
        && (pred.align.swap_xhand + pred.align.swap_shand > 0
            || pred.align.ins_dbl_adj + pred.align.ins_echo + pred.align.del_dbl > 0)
        && pred.target_zipf >= 4.2
        && delta_lm >= 0.70
        && pred.prob >= 0.60;
    let strong_low_zipf_1edit = cur_z <= 2.8
        && first_match
        && pred.align.dl_ops == 1
        && pred.align.del_dbl == 1
        && pred.target_zipf >= 5.0
        && pred.target_zipf >= cur_z + 2.6
        && delta_lm >= 0.35
        && pred.runner_up_align.map_or(true, |r| {
            r.cost >= pred.align.cost + 0.25 || pred.target_zipf >= pred.runner_up_zipf + 1.5
        });

    // Guard against leading-char protected prefix false positives (e.g. `hjudgement` -> `judgement`)
    let lead_protected = layout == Layout::Us
        && !first_match
        && pred.align.dl_ops == 1
        && pred.target.chars().count() + 1 == clen
        && US_LEAD_INS_PROTECTED.contains(chars[0])
        && pred.prob < threshold;

    if !lead_protected
        && (pred.prob >= threshold
            || strong_oov_1edit
            || strong_oov_swap_or_double
            || strong_low_zipf_1edit)
        && pred.target_zipf >= cur_z + 1.4
    {
        let kind = if pred.align.swap_xhand + pred.align.swap_shand > 0 {
            "swap"
        } else if pred.align.del_cnt > 0 && pred.align.dl_ops == 1 {
            "omit"
        } else if pred.align.ins_dbl_adj + pred.align.ins_adj + pred.align.ins_echo > 0
            && pred.align.dl_ops == 1
        {
            "insert"
        } else if pred.align.dl_ops >= 2 {
            "edit2"
        } else {
            "sub"
        };
        return make_decision(
            layout,
            &raw,
            lead,
            core,
            trail,
            &pred.target,
            kind,
            format!(
                "typo:{kind}(p={:.2}, z:{cur_z:.1}->{:.1}, cost={:.2})",
                pred.prob, pred.target_zipf, pred.align.cost
            ),
        );
    }

    // Contextual OOV rescue using ContextGRU-LM when MLP is borderline
    if !prev_words.is_empty() && cur_z == 0.0 && pred.prob >= 0.45 && pred.align.cost <= 1.2 {
        if let Some(ctx) = det.ctx(layout) {
            let cands = vec![lower.clone(), pred.target.clone()];
            let scores = ctx.score_candidates(prev_words, &cands, &[]);
            if scores.len() == 2 && (scores[1] - scores[0]) >= 3.5 && scores[1] >= -10.5 {
                return make_decision(
                    layout,
                    &raw,
                    lead,
                    core,
                    trail,
                    &pred.target,
                    "ctx",
                    format!(
                        "typo:ctx(p={:.2}, gain={:+.1}, lp={:.1})",
                        pred.prob,
                        scores[1] - scores[0],
                        scores[1]
                    ),
                );
            }
        }
    }

    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn helpers_match_python_semantics() {
        assert_eq!(dedup_skeleton("dillema"), "dilema");
        assert_eq!(dedup_skeleton("dilemma"), "dilema");
        assert_eq!(vowel_runs("dillema"), vec!["i", "e", "a"]);

        assert!(is_key_chatter_of("suggggeestions", "suggestions"));
        assert!(is_key_chatter_of("commmmments", "comments"));
        assert!(!is_key_chatter_of("gooood", "good"));
        assert!(!is_key_chatter_of("pleeease", "please"));
        assert!(!is_key_chatter_of("yessss", "yes"));

        assert_eq!(dl_le("referh", "refresh", 2), 2);
        assert_eq!(dl_le("movei", "movie", 2), 1);
        assert_eq!(dl_le("abcdef", "xyz", 2), 3);

        assert!(is_subseq("refreh", "refresh"));
        assert!(!is_subseq("referh", "refresh"));

        let strips = hebrew_proclitic_strips("והשלום", 3, 3);
        assert_eq!(
            strips,
            vec![
                ("".to_string(), "והשלום".to_string()),
                ("ו".to_string(), "השלום".to_string()),
                ("וה".to_string(), "שלום".to_string()),
                ("והש".to_string(), "לום".to_string()),
            ]
        );

        assert_eq!(en_lower_acronym_typo("ptla"), Some("ptal"));
        assert_eq!(en_lower_acronym_typo("lgmt"), Some("lgtm"));
        assert_eq!(en_lower_acronym_typo("tdlr"), Some("tldr"));
        assert_eq!(en_lower_acronym_typo("PTLA"), None);
    }
}
