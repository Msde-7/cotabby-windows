//! Core bilingual language detector + neural typo fixer (CharGRU + TypoMLP + ContextGRU + wordfreq).

use rustc_hash::FxHashSet;
use std::io;
use std::path::Path;

use crate::context_lm::ContextGRULM;
use crate::keyboard_align::key_distance;
use crate::keycodes::{render_keystrokes, KeyStroke, Layout};
use crate::neural_lm::NeuralCharLM;
use crate::typo_model::{
    best_missing_space_split, is_us_uk_spelling_twin, is_valid_morph_form, NoisyChannelTypoEngine,
};
use crate::wordfreq::WordFreqTable;

#[derive(Debug, Clone)]
pub struct SwitchDecision {
    pub from_layout: Layout,
    pub to_layout: Layout,
    pub from_text: String,
    pub to_text: String,
    pub reason: String,
}

#[derive(Debug, Clone)]
pub struct TypoDecision {
    pub layout: Layout,
    pub from_text: String,
    pub to_text: String,
    pub kind: String,
    pub reason: String,
}

pub struct LanguageDetector {
    pub min_word_length: usize,
    pub wf_en: WordFreqTable,
    pub wf_he: WordFreqTable,
    pub lm_en: NeuralCharLM,
    pub lm_he: NeuralCharLM,
    pub ctx_en: Option<ContextGRULM>,
    pub ctx_he: Option<ContextGRULM>,
    pub typo_en: NoisyChannelTypoEngine,
    pub typo_he: NoisyChannelTypoEngine,
    pub ignore_words: FxHashSet<String>,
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
    // Digits mixed with letters (e.g. v2, h264, user42)
    let has_digit = s.chars().any(|c| c.is_ascii_digit());
    let has_alpha = s.chars().any(|c| c.is_alphabetic());
    if has_digit && has_alpha {
        return true;
    }
    // camelCase or PascalCase code identifier (lowercase followed by uppercase)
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
        Layout::Us => &['.', ',', '!', '?', ';', ':', '"', '\'', '(', ')', '[', ']', '{', '}', '<', '>', '-'],
        Layout::Il => &['.', '!', '?', ':', '"', '(', ')', '[', ']', '{', '}', '<', '>', '-'],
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
    // Sofit letters (ךםןףץ) cannot appear in non-final position of a native Hebrew word
    chars[..chars.len() - 1]
        .iter()
        .any(|c| matches!(c, 'ך' | 'ם' | 'ן' | 'ף' | 'ץ'))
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

impl LanguageDetector {
    pub fn load(models_dir: &Path, min_word_length: usize, ignore_words: FxHashSet<String>) -> io::Result<Self> {
        let wf_en = WordFreqTable::load(&models_dir.join("wordfreq_en.bin"), "en")?;
        let wf_he = WordFreqTable::load(&models_dir.join("wordfreq_he.bin"), "he")?;
        let lm_en = NeuralCharLM::load(&models_dir.join("char_lm_en.npz"))?;
        let lm_he = NeuralCharLM::load(&models_dir.join("char_lm_he.npz"))?;
        let ctx_en = ContextGRULM::load(&models_dir.join("ctx_lm_en.npz"), "en").ok();
        let ctx_he = ContextGRULM::load(&models_dir.join("ctx_lm_he.npz"), "he").ok();

        let mlp_en = models_dir.join("typo_mlp_en.npz");
        let mlp_he = models_dir.join("typo_mlp_he.npz");
        // Pre-warm both skip-bigram indexes eagerly at startup (takes ~20ms in Rust, zero mid-typing stall!)
        let typo_en = NoisyChannelTypoEngine::build(Layout::Us, &wf_en, Some(&mlp_en));
        let typo_he = NoisyChannelTypoEngine::build(Layout::Il, &wf_he, Some(&mlp_he));

        Ok(Self {
            min_word_length: min_word_length.max(2),
            wf_en,
            wf_he,
            lm_en,
            lm_he,
            ctx_en,
            ctx_he,
            typo_en,
            typo_he,
            ignore_words,
        })
    }

    pub fn model_info(&self) -> &'static str {
        "Rust(CharGRU-LM + TypoMLP + ContextGRU-LM + wordfreq)"
    }

    pub fn wf(&self, layout: Layout) -> &WordFreqTable {
        match layout {
            Layout::Us => &self.wf_en,
            Layout::Il => &self.wf_he,
        }
    }

    pub fn lm(&self, layout: Layout) -> &NeuralCharLM {
        match layout {
            Layout::Us => &self.lm_en,
            Layout::Il => &self.lm_he,
        }
    }

    pub fn ctx(&self, layout: Layout) -> Option<&ContextGRULM> {
        match layout {
            Layout::Us => self.ctx_en.as_ref(),
            Layout::Il => self.ctx_he.as_ref(),
        }
    }

    pub fn typo_engine(&self, layout: Layout) -> &NoisyChannelTypoEngine {
        match layout {
            Layout::Us => &self.typo_en,
            Layout::Il => &self.typo_he,
        }
    }

    /// Score a word's log-likelihood under `layout` combining CharGRU-LM + wordfreq Zipf.
    fn score_layout(&self, raw: &str, layout: Layout) -> (f32, f32, f32) {
        let core = strip_outer_punct(raw, layout);
        let lower = if layout == Layout::Us {
            core.to_lowercase()
        } else {
            core.to_string()
        };
        if !is_valid_script(&lower, layout) {
            return (-25.0, -20.0, 0.0);
        }
        let z = self.wf(layout).zipf(&lower);
        let lm = self.lm(layout).mean_log_prob(&lower);
        let mut score = lm + z * 0.72;
        if layout == Layout::Il && has_illegal_hebrew_sofit(&lower) {
            score -= 4.5;
        }
        (score, lm, z)
    }

    /// Detect wrong keyboard layout on a completed word (delegates to full `detector_switch`).
    pub fn detect(
        &self,
        keys: &[KeyStroke],
        current_layout: Layout,
        enabled_layouts: &[Layout],
    ) -> Option<SwitchDecision> {
        self.detect_switch(keys, current_layout, enabled_layouts, 0)
    }

    /// Live mid-word layout detection on a partial prefix (delegates to full `detector_switch`).
    pub fn detect_mid_word(
        &self,
        keys: &[KeyStroke],
        current_layout: Layout,
        enabled_layouts: &[Layout],
    ) -> Option<SwitchDecision> {
        self.detect_prefix(keys, current_layout, enabled_layouts, 0)
    }

    /// Full neural + keyboard-aware minor typo correction (delegates to `detector_typo`).
    pub fn suggest_minor_typo(
        &self,
        keys: &[KeyStroke],
        layout: Layout,
        prev_words: &[String],
    ) -> Option<TypoDecision> {
        crate::detector_typo::suggest_minor_typo_extended(self, keys, layout, prev_words)
    }

    /// Detect missing-space typos (delegates to full `detector_space_ctx`).
    pub fn suggest_missing_space_typo(&self, keys: &[KeyStroke], layout: Layout) -> Option<TypoDecision> {
        crate::detector_space_ctx::suggest_missing_space_typo(self, keys, layout)
    }

    /// Detect space-shift / accidental-space merge typos across two adjacent tokens.
    pub fn suggest_space_shift_typo(
        &self,
        prev_keys: &[KeyStroke],
        cur_keys: &[KeyStroke],
        layout: Layout,
        prev_context_words: &[String],
    ) -> Option<TypoDecision> {
        crate::detector_space_ctx::suggest_space_shift_typo(
            self,
            prev_keys,
            cur_keys,
            layout,
            prev_context_words,
            false,
        )
    }

    /// Detect contextual real-word / lookahead / trigram typos across `(prev_keys, cur_keys)`.
    pub fn suggest_context_typo(
        &self,
        prev_keys: &[KeyStroke],
        cur_keys: &[KeyStroke],
        layout: Layout,
        prev_context_words: &[String],
    ) -> Option<(TypoDecision, bool)> {
        crate::detector_space_ctx::suggest_context_typo(
            self,
            prev_keys,
            cur_keys,
            layout,
            prev_context_words,
            &[],
        )
    }

    #[allow(dead_code)]
    fn _detect_legacy(
        &self,
        keys: &[KeyStroke],
        current_layout: Layout,
        enabled_layouts: &[Layout],
    ) -> Option<SwitchDecision> {
        if enabled_layouts.len() < 2 || keys.len() < self.min_word_length {
            return None;
        }
        let target_layout = current_layout.other();
        if !enabled_layouts.contains(&target_layout) {
            return None;
        }

        let from_text = render_keystrokes(keys, current_layout);
        let to_text = render_keystrokes(keys, target_layout);
        if from_text == to_text || from_text.is_empty() {
            return None;
        }
        if is_url_or_code_token(&from_text) {
            return None;
        }
        let cur_core = strip_outer_punct(&from_text, current_layout).to_lowercase();
        if self.ignore_words.contains(&cur_core) {
            return None;
        }

        let (cur_score, cur_lm, cur_z) = self.score_layout(&from_text, current_layout);
        let (tgt_score, tgt_lm, tgt_z) = self.score_layout(&to_text, target_layout);

        // Protect real words in current layout
        if cur_z >= 3.2 && tgt_z < cur_z + 2.5 {
            return None;
        }
        if cur_z >= 4.2 {
            return None;
        }

        let delta = tgt_score - cur_score;
        let char_len = strip_outer_punct(&to_text, target_layout).chars().count();
        let min_delta = if char_len <= 2 {
            4.2
        } else if char_len == 3 {
            2.6
        } else {
            1.8
        };

        // Never switch layout when `from_text` is a close 1-edit typo of a very common word
        // in `current_layout` (e.g. 'btho' -> 'both', 'hteh' -> 'the') and target isn't much stronger.
        if tgt_z < 4.8 && char_len >= 4 {
            let cur_eng = self.typo_engine(current_layout);
            let aligned = cur_eng.retrieve_and_align(&cur_core, 4);
            if let Some((_, best_z, best_al)) = aligned.first() {
                if best_al.dl_ops == 1 && best_al.cost <= 0.85 && *best_z >= 4.5 && *best_z >= tgt_z + 0.8 {
                    return None;
                }
            }
        }
        // Protect short 4-char Latin tech/brand tokens (e.g. 'xpro') when Hebrew target is rare (< 3.8)
        if current_layout == Layout::Us && char_len == 4 && tgt_z < 3.8 && cur_lm >= -4.8 {
            return None;
        }

        // 3-char layout switches need stronger Zipf evidence so rare/nonsense 3-letter words
        // (e.g. Hebrew typo "אםז" -> Latin "toz" z=1.6) never falsely flip layouts.
        let min_tgt_z = if char_len <= 3 { 3.0 } else { 1.8 };
        let lm_only_ok = char_len >= 4 && tgt_lm >= -3.6 && delta >= 3.0;

        if delta >= min_delta && (tgt_z >= min_tgt_z || lm_only_ok) {
            return Some(SwitchDecision {
                from_layout: current_layout,
                to_layout: target_layout,
                from_text,
                to_text,
                reason: format!(
                    "model(Δ={delta:+.2}, lm:{cur_lm:.2}->{tgt_lm:.2}, z:{cur_z:.1}->{tgt_z:.1})"
                ),
            });
        }
        None
    }

    #[allow(dead_code)]
    fn _detect_mid_word_legacy(
        &self,
        keys: &[KeyStroke],
        current_layout: Layout,
        enabled_layouts: &[Layout],
    ) -> Option<SwitchDecision> {
        if enabled_layouts.len() < 2 || keys.len() < 4 {
            return None;
        }
        let target_layout = current_layout.other();
        if !enabled_layouts.contains(&target_layout) {
            return None;
        }
        let from_text = render_keystrokes(keys, current_layout);
        let to_text = render_keystrokes(keys, target_layout);
        if from_text == to_text || is_url_or_code_token(&from_text) {
            return None;
        }
        let cur_clean = if current_layout == Layout::Us {
            from_text.to_lowercase()
        } else {
            from_text.clone()
        };
        let tgt_clean = if target_layout == Layout::Us {
            to_text.to_lowercase()
        } else {
            to_text.clone()
        };
        if !is_valid_script(&tgt_clean, target_layout) {
            return None;
        }
        if target_layout == Layout::Il && has_illegal_hebrew_sofit(&tgt_clean) {
            return None;
        }
        let cur_z = self.wf(current_layout).zipf(&cur_clean);
        if cur_z >= 2.0 {
            return None;
        }
        let cur_plm = self.lm(current_layout).prefix_mean_log_prob(&cur_clean);
        let tgt_plm = self.lm(target_layout).prefix_mean_log_prob(&tgt_clean);
        let tgt_z = self.wf(target_layout).zipf(&tgt_clean);
        let delta = (tgt_plm - cur_plm) + tgt_z * 0.35;

        if delta >= 3.2 && tgt_plm >= -3.4 && cur_plm <= -4.4 {
            return Some(SwitchDecision {
                from_layout: current_layout,
                to_layout: target_layout,
                from_text,
                to_text,
                reason: format!(
                    "mid-word(Δ={delta:+.2}, plm:{cur_plm:.2}->{tgt_plm:.2}, z:{tgt_z:.1})"
                ),
            });
        }
        None
    }

    #[allow(dead_code)]
    fn _suggest_minor_typo_legacy(
        &self,
        keys: &[KeyStroke],
        layout: Layout,
        prev_words: &[String],
    ) -> Option<TypoDecision> {
        let raw = render_keystrokes(keys, layout);
        if raw.is_empty() || is_url_or_code_token(&raw) {
            return None;
        }
        let core = strip_outer_punct(&raw, layout);
        let lead_len = raw.find(core).unwrap_or(0);
        let lead = &raw[..lead_len];
        let trail = &raw[lead_len + core.len()..];

        let lower = if layout == Layout::Us {
            core.to_lowercase()
        } else {
            core.to_string()
        };
        if self.ignore_words.contains(&lower) || !is_valid_script(&lower, layout) {
            return None;
        }
        if lower.contains('"') {
            return None;
        }
        if lower.contains('\'') {
            if layout == Layout::Us {
                if let Some(fixed_contraction) = self.fix_en_contraction(&lower) {
                    let fixed = format!("{lead}{}{trail}", preserve_case(core, &fixed_contraction));
                    return Some(TypoDecision {
                        layout,
                        from_text: raw,
                        to_text: fixed,
                        kind: "contraction".to_string(),
                        reason: format!("typo:contraction({lower}->{fixed_contraction})"),
                    });
                }
            }
            return None;
        }
        let clen = lower.chars().count();
        if clen < 3 || clen > 22 {
            return None;
        }

        let wf = self.wf(layout);
        let cur_z = wf.zipf(&lower);
        let engine = self.typo_engine(layout);
        let lm = self.lm(layout);

        // Handle 3-letter high-confidence swaps (e.g. 'teh' -> 'the', 'cna' -> 'can')
        if clen == 3 && cur_z <= 3.1 {
            let chars: Vec<char> = lower.chars().collect();
            let mut best_swap: Option<(f32, String)> = None;
            for i in 0..2 {
                if chars[i] != chars[i + 1] {
                    let mut c = chars.clone();
                    c.swap(i, i + 1);
                    let cand: String = c.into_iter().collect();
                    let cz = wf.zipf(&cand);
                    if cz >= 5.5 && cz >= cur_z + 2.8 {
                        if best_swap.as_ref().map_or(true, |(bz, _)| cz > *bz) {
                            best_swap = Some((cz, cand));
                        }
                    }
                }
            }
            if let Some((cz, cand)) = best_swap {
                let fixed = format!("{lead}{}{trail}", preserve_case(core, &cand));
                return Some(TypoDecision {
                    layout,
                    from_text: raw,
                    to_text: fixed,
                    kind: "swap".to_string(),
                    reason: format!("typo:swap(z:{cur_z:.1}->{cz:.1})"),
                });
            }
            return None;
        }

        // Protect established real words (unless rare noise <= 3.3 or contextual real-word slip)
        if cur_z >= 3.3 {
            if !prev_words.is_empty() {
                if let Some(ctx_dec) = self.try_context_real_word_fix(
                    &raw, lead, core, trail, &lower, cur_z, layout, prev_words,
                ) {
                    return Some(ctx_dec);
                }
            }
            return None;
        }

        // Fast leading-graze check: e.g. 'dstill' -> 'still', 'fdeels' -> 'feels'
        // (extra adjacent key accidentally grazed before a common word)
        if cur_z == 0.0 && clen >= 5 {
            let chars: Vec<char> = lower.chars().collect();
            if key_distance(chars[0], chars[1], layout) <= 1.45 {
                let tail: String = chars[1..].iter().collect();
                let tail_z = wf.zipf(&tail);
                if tail_z >= 4.5 && !is_valid_morph_form(&lower, layout, &engine.index.word_to_zipf, true) {
                    let cur_lm = lm.mean_log_prob(&lower);
                    let tail_lm = lm.mean_log_prob(&tail);
                    if tail_lm - cur_lm >= 0.45 {
                        let fixed = format!("{lead}{}{trail}", preserve_case(core, &tail));
                        return Some(TypoDecision {
                            layout,
                            from_text: raw,
                            to_text: fixed,
                            kind: "insert".to_string(),
                            reason: format!("typo:lead-graze(z:0.0->{tail_z:.1}, Δlm:{:+.2})", tail_lm - cur_lm),
                        });
                    }
                }
            }
        }

        let pred = engine.predict(&lower, cur_z, lm, 16)?;
        let scorer = engine.scorer.as_ref()?;
        if is_us_uk_spelling_twin(&lower, &pred.target) {
            return None;
        }

        // Guard productive morphology & missing-space splits
        if is_valid_morph_form(&lower, layout, &engine.index.word_to_zipf, false) && pred.prob < 0.985 {
            return None;
        }
        let (split_z, _, _) = best_missing_space_split(&lower, &engine.index.word_to_zipf);
        if split_z >= 4.4 && pred.prob < 0.98 {
            return None;
        }

        let threshold = scorer.threshold.max(0.82);
        let cur_lm = lm.mean_log_prob(&lower);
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
            && pred
                .runner_up_align
                .map_or(true, |r| r.cost >= pred.align.cost + 0.30 || pred.target_zipf >= pred.runner_up_zipf + 1.5);
        let strong_oov_swap_or_double = cur_z == 0.0
            && first_match
            && pred.align.cost <= 0.90
            && (pred.align.swap_xhand + pred.align.swap_shand > 0
                || pred.align.ins_dbl_adj + pred.align.ins_echo + pred.align.del_dbl > 0)
            && pred.target_zipf >= 4.2
            && delta_lm >= 0.70
            && pred.prob >= 0.60;
        // High-confidence omitted double-letter fix for low-Zipf misspellings
        // (e.g. 'beter' -> 'better', 'hapen' -> 'happen', 'diferent' -> 'different')
        let strong_low_zipf_1edit = cur_z <= 2.8
            && first_match
            && pred.align.dl_ops == 1
            && pred.align.del_dbl == 1
            && pred.target_zipf >= 5.0
            && pred.target_zipf >= cur_z + 2.6
            && delta_lm >= 0.35
            && pred
                .runner_up_align
                .map_or(true, |r| r.cost >= pred.align.cost + 0.25 || pred.target_zipf >= pred.runner_up_zipf + 1.5);

        if (pred.prob >= threshold || strong_oov_1edit || strong_oov_swap_or_double || strong_low_zipf_1edit)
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
            let fixed = format!("{lead}{}{trail}", preserve_case(core, &pred.target));
            return Some(TypoDecision {
                layout,
                from_text: raw,
                to_text: fixed,
                kind: kind.to_string(),
                reason: format!(
                    "typo:{kind}(p={:.2}, z:{cur_z:.1}->{:.1}, cost={:.2})",
                    pred.prob, pred.target_zipf, pred.align.cost
                ),
            });
        }

        // Contextual OOV rescue using ContextGRU-LM when MLP is borderline
        if !prev_words.is_empty() && cur_z == 0.0 && pred.prob >= 0.45 && pred.align.cost <= 1.2 {
            if let Some(ctx) = self.ctx(layout) {
                let cands = vec![lower.clone(), pred.target.clone()];
                let scores = ctx.score_candidates(prev_words, &cands, &[]);
                if scores.len() == 2 && (scores[1] - scores[0]) >= 3.5 && scores[1] >= -10.5 {
                    let fixed = format!("{lead}{}{trail}", preserve_case(core, &pred.target));
                    return Some(TypoDecision {
                        layout,
                        from_text: raw,
                        to_text: fixed,
                        kind: "ctx".to_string(),
                        reason: format!(
                            "typo:ctx(p={:.2}, gain={:+.1}, lp={:.1})",
                            pred.prob,
                            scores[1] - scores[0],
                            scores[1]
                        ),
                    });
                }
            }
        }

        None
    }

    /// Fix common OOV English contraction typos like `sdon't` -> `don't`, `don'ts` -> `don't`, `dno't` -> `don't`.
    fn fix_en_contraction(&self, lower: &str) -> Option<String> {
        const CONTRACTIONS: &[&str] = &[
            "don't", "can't", "won't", "isn't", "aren't", "wasn't", "weren't", "didn't",
            "doesn't", "haven't", "hasn't", "hadn't", "shouldn't", "couldn't", "wouldn't",
            "you're", "we're", "they're", "it's", "that's", "what's", "there's", "here's",
            "who's", "let's", "i'm", "i've", "i'll", "i'd", "you've", "you'll", "you'd",
            "we've", "we'll", "we'd", "they've", "they'll", "they'd", "he's", "she's",
        ];
        if CONTRACTIONS.contains(&lower) {
            return None;
        }
        let chars: Vec<char> = lower.chars().collect();
        if chars.len() < 4 || chars.len() > 12 {
            return None;
        }
        // 1) Leading adjacent graze: e.g. `sdon't` -> `don't`
        if key_distance(chars[0], chars[1], Layout::Us) <= 1.45 {
            let tail: String = chars[1..].iter().collect();
            if CONTRACTIONS.contains(&tail.as_str()) {
                return Some(tail);
            }
        }
        // 2) Trailing adjacent graze: e.g. `don'tr` -> `don't`
        let n = chars.len();
        if key_distance(chars[n - 1], chars[n - 2], Layout::Us) <= 1.45 {
            let head: String = chars[..n - 1].iter().collect();
            if CONTRACTIONS.contains(&head.as_str()) {
                return Some(head);
            }
        }
        // 3) Adjacent swap: e.g. `dno't` -> `don't`, `cna't` -> `can't`
        for i in 0..n - 1 {
            if chars[i] != chars[i + 1] {
                let mut c = chars.clone();
                c.swap(i, i + 1);
                let cand: String = c.into_iter().collect();
                if CONTRACTIONS.contains(&cand.as_str()) {
                    return Some(cand);
                }
            }
        }
        None
    }

    #[allow(clippy::too_many_arguments)]
    fn try_context_real_word_fix(
        &self,
        raw: &str,
        lead: &str,
        core: &str,
        trail: &str,
        lower: &str,
        cur_z: f32,
        layout: Layout,
        prev_words: &[String],
    ) -> Option<TypoDecision> {
        let ctx = self.ctx(layout)?;
        if cur_z >= 5.2 {
            return None;
        }
        let engine = self.typo_engine(layout);
        let aligned = engine.retrieve_and_align(lower, 8);
        let mut cands = vec![lower.to_string()];
        let mut cand_meta: Vec<(String, f32, f32)> = Vec::new();
        for (w, z, al) in aligned {
            if al.dl_ops == 1 && al.cost <= 0.90 && z >= cur_z + 1.8 && !is_us_uk_spelling_twin(lower, &w) {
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

    #[allow(dead_code)]
    fn _suggest_missing_space_typo_legacy(&self, keys: &[KeyStroke], layout: Layout) -> Option<TypoDecision> {
        let raw = render_keystrokes(keys, layout);
        if raw.is_empty() || is_url_or_code_token(&raw) {
            return None;
        }
        let core = strip_outer_punct(&raw, layout);
        let lead_len = raw.find(core).unwrap_or(0);
        let lead = &raw[..lead_len];
        let trail = &raw[lead_len + core.len()..];
        let lower = if layout == Layout::Us {
            core.to_lowercase()
        } else {
            core.to_string()
        };
        if !is_valid_script(&lower, layout) || self.ignore_words.contains(&lower) {
            return None;
        }
        let cur_z = self.wf(layout).zipf(&lower);
        if cur_z >= 2.0 {
            return None;
        }
        let engine = self.typo_engine(layout);
        if is_valid_morph_form(&lower, layout, &engine.index.word_to_zipf, false) {
            return None;
        }
        let (split_z, a, b) = best_missing_space_split(&lower, &engine.index.word_to_zipf);
        if split_z >= 4.6 {
            let joined = format!("{a} {b}");
            let fixed = format!("{lead}{}{trail}", preserve_case(core, &joined));
            return Some(TypoDecision {
                layout,
                from_text: raw,
                to_text: fixed,
                kind: "split".to_string(),
                reason: format!("typo:split(z:{cur_z:.1}->{split_z:.1})"),
            });
        }
        None
    }

    /// Detect accidental-space split typos across two adjacent tokens (e.g. `i f` -> `if`, `t hing` -> `thing`).
    pub fn suggest_space_merge(&self, prev_word: &str, cur_word: &str, layout: Layout) -> Option<String> {
        let p = prev_word.trim();
        let c = cur_word.trim();
        let p_len = p.chars().count();
        let c_len = c.chars().count();
        if p_len != 1 || c_len == 0 || c_len > 10 {
            return None;
        }
        let pl = if layout == Layout::Us { p.to_lowercase() } else { p.to_string() };
        let cl = if layout == Layout::Us { c.to_lowercase() } else { c.to_string() };
        if !is_valid_script(&pl, layout) || !is_valid_script(&cl, layout) {
            return None;
        }
        let wf = self.wf(layout);
        // Never merge if `cur` is already a real standalone word (e.g. "a dog", "i think")
        let cur_z = wf.zipf(&cl);
        let cur_is_real = if c_len == 1 {
            matches!(cl.as_str(), "a" | "i")
        } else {
            cur_z >= 3.2
        };
        if cur_is_real {
            return None;
        }
        let merged = format!("{pl}{cl}");
        let mz = wf.zipf(&merged);
        if mz >= 5.2 && (c_len == 1 || mz >= cur_z + 2.5) {
            return Some(preserve_case(p, &merged));
        }
        None
    }
}
