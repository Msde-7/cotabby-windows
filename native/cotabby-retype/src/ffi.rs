//! C ABI for calling `LanguageDetector` from .NET P/Invoke (`cotabby_retype.dll`).
//!
//! All strings are UTF-8 null-terminated C strings. Caller frees returned strings with
//! `cotabby_retype_free_string` and frees the engine handle with `cotabby_retype_destroy`.

use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::path::Path;
use std::ptr;

use rustc_hash::FxHashSet;
use serde::{Deserialize, Serialize};

use crate::detector::LanguageDetector;
use crate::keycodes::{render_keystrokes, string_to_keystrokes, Layout};

pub struct RetypeEngine {
    detector: LanguageDetector,
}

#[derive(Debug, Deserialize)]
pub struct AmbigWordInput {
    pub text: String,
    pub layout: String,
}

#[derive(Debug, Deserialize)]
pub struct EvaluateRequest {
    #[serde(default = "default_mode")]
    pub mode: String,
    pub word: String,
    #[serde(default)]
    pub prev_word: Option<String>,
    #[serde(default)]
    pub prev_context: Vec<String>,
    #[serde(default)]
    pub layout: Option<String>,
    #[serde(default = "default_enabled_layouts")]
    pub enabled_layouts: Vec<String>,
    #[serde(default = "default_true")]
    pub allow_typo_correction: bool,
    #[serde(default = "default_true")]
    pub allow_context_and_space_fixes: bool,
    #[serde(default)]
    pub allow_layout_switch: bool,
    #[serde(default)]
    pub prev_ambig_words: Vec<AmbigWordInput>,
}

fn default_mode() -> String {
    "committed".to_string()
}

fn default_enabled_layouts() -> Vec<String> {
    vec!["us".to_string(), "il".to_string()]
}

fn default_true() -> bool {
    true
}

#[derive(Debug, Serialize, Deserialize, PartialEq, Eq)]
pub struct EvaluateResponse {
    pub action: String,
    pub kind: String,
    pub from_text: String,
    pub to_text: String,
    pub replaces_prev_word: bool,
    pub back_correct_count: usize,
    pub back_correct_words: Vec<String>,
    pub from_layout: String,
    pub to_layout: String,
    pub reason: String,
}

impl EvaluateResponse {
    fn none(layout: Layout) -> Self {
        let code = layout.as_str().to_string();
        Self {
            action: "none".to_string(),
            kind: String::new(),
            from_text: String::new(),
            to_text: String::new(),
            replaces_prev_word: false,
            back_correct_count: 0,
            back_correct_words: Vec::new(),
            from_layout: code.clone(),
            to_layout: code,
            reason: String::new(),
        }
    }
}

fn infer_layout(word: &str, explicit: Option<&str>) -> Layout {
    if let Some(code) = explicit.and_then(Layout::from_code) {
        return code;
    }
    if word.chars().any(|c| ('\u{05d0}'..='\u{05ea}').contains(&c)) {
        Layout::Il
    } else {
        Layout::Us
    }
}

fn collect_back_correctable(
    det: &LanguageDetector,
    prev_ambig: &[AmbigWordInput],
    from_layout: Layout,
    to_layout: Layout,
) -> Vec<String> {
    let mut chosen: Vec<String> = Vec::new();
    for item in prev_ambig.iter().rev().take(2) {
        let Some(play) = Layout::from_code(&item.layout) else {
            break;
        };
        if play != from_layout {
            break;
        }
        let Some(pkeys) = string_to_keystrokes(&item.text, from_layout) else {
            break;
        };
        let cur_txt = render_keystrokes(&pkeys, from_layout).to_lowercase();
        let tgt_txt = render_keystrokes(&pkeys, to_layout);
        let tgt_lower = tgt_txt.to_lowercase();
        if cur_txt == tgt_lower || tgt_lower.is_empty() {
            break;
        }
        let cur_z = det.wf(from_layout).zipf(&cur_txt);
        let tgt_z = det.wf(to_layout).zipf(&tgt_lower);
        if tgt_z >= 4.5 && tgt_z > cur_z + 0.5 {
            chosen.push(tgt_txt);
        } else {
            break;
        }
    }
    chosen.reverse();
    chosen
}

pub fn evaluate(det: &LanguageDetector, req: &EvaluateRequest) -> EvaluateResponse {
    let layout = infer_layout(&req.word, req.layout.as_deref());
    if req.word.is_empty() {
        return EvaluateResponse::none(layout);
    }
    let Some(keys) = string_to_keystrokes(&req.word, layout) else {
        return EvaluateResponse::none(layout);
    };

    let enabled_layouts: Vec<Layout> = req
        .enabled_layouts
        .iter()
        .filter_map(|s| Layout::from_code(s))
        .collect();

    if req.mode == "mid_word" {
        if req.allow_layout_switch && enabled_layouts.len() >= 2 {
            if let Some(dec) = det.detect_mid_word(&keys, layout, &enabled_layouts) {
                let back = collect_back_correctable(
                    det,
                    &req.prev_ambig_words,
                    dec.from_layout,
                    dec.to_layout,
                );
                return EvaluateResponse {
                    action: "switch".to_string(),
                    kind: "mid_word_switch".to_string(),
                    from_text: dec.from_text,
                    to_text: dec.to_text,
                    replaces_prev_word: false,
                    back_correct_count: back.len(),
                    back_correct_words: back,
                    from_layout: dec.from_layout.as_str().to_string(),
                    to_layout: dec.to_layout.as_str().to_string(),
                    reason: dec.reason,
                };
            }
        }
        return EvaluateResponse::none(layout);
    }

    // 1. Wrong keyboard layout detection on a completed word.
    if req.allow_layout_switch && enabled_layouts.len() >= 2 {
        if let Some(dec) = det.detect(&keys, layout, &enabled_layouts) {
            let back = collect_back_correctable(
                det,
                &req.prev_ambig_words,
                dec.from_layout,
                dec.to_layout,
            );
            return EvaluateResponse {
                action: "switch".to_string(),
                kind: "switch".to_string(),
                from_text: dec.from_text,
                to_text: dec.to_text,
                replaces_prev_word: false,
                back_correct_count: back.len(),
                back_correct_words: back,
                from_layout: dec.from_layout.as_str().to_string(),
                to_layout: dec.to_layout.as_str().to_string(),
                reason: dec.reason,
            };
        }
    }

    if !req.allow_typo_correction {
        return EvaluateResponse::none(layout);
    }

    // 2. Two-word space-shift, accidental-space merge, and contextual / lookahead / trigram typos
    // (matches `daemon.rs` order so lookahead fixes run before single-word minor typos).
    if req.allow_context_and_space_fixes {
        if let Some(prev_word) = req.prev_word.as_deref().filter(|s| !s.is_empty()) {
            if let Some(prev_keys) = string_to_keystrokes(prev_word, layout) {
                let prev_ctx_before: &[String] = if req.prev_context.len() > 1 {
                    &req.prev_context[..req.prev_context.len() - 1]
                } else {
                    &[]
                };

                if let Some(td) = det.suggest_space_shift_typo(&prev_keys, &keys, layout, prev_ctx_before) {
                    return EvaluateResponse {
                        action: "typo".to_string(),
                        kind: td.kind,
                        from_text: td.from_text,
                        to_text: td.to_text,
                        replaces_prev_word: true,
                        back_correct_count: 0,
                        back_correct_words: Vec::new(),
                        from_layout: layout.as_str().to_string(),
                        to_layout: layout.as_str().to_string(),
                        reason: td.reason,
                    };
                }

                if let Some(merged) = det.suggest_space_merge(prev_word, &req.word, layout) {
                    return EvaluateResponse {
                        action: "typo".to_string(),
                        kind: "space_merge".to_string(),
                        from_text: format!("{prev_word} {}", req.word),
                        to_text: merged,
                        replaces_prev_word: true,
                        back_correct_count: 0,
                        back_correct_words: Vec::new(),
                        from_layout: layout.as_str().to_string(),
                        to_layout: layout.as_str().to_string(),
                        reason: "accidental_space_merge".to_string(),
                    };
                }

                if let Some((td, replaces_prev)) =
                    det.suggest_context_typo(&prev_keys, &keys, layout, prev_ctx_before)
                {
                    return EvaluateResponse {
                        action: "typo".to_string(),
                        kind: td.kind,
                        from_text: td.from_text,
                        to_text: td.to_text,
                        replaces_prev_word: replaces_prev,
                        back_correct_count: 0,
                        back_correct_words: Vec::new(),
                        from_layout: layout.as_str().to_string(),
                        to_layout: layout.as_str().to_string(),
                        reason: td.reason,
                    };
                }
            }
        }
    }

    // 3. Minor single-word typo correction (deterministic + neural CharGRU/TypoMLP/ContextGRU).
    if let Some(td) = det.suggest_minor_typo(&keys, layout, &req.prev_context) {
        return EvaluateResponse {
            action: "typo".to_string(),
            kind: td.kind,
            from_text: td.from_text,
            to_text: td.to_text,
            replaces_prev_word: false,
            back_correct_count: 0,
            back_correct_words: Vec::new(),
            from_layout: layout.as_str().to_string(),
            to_layout: layout.as_str().to_string(),
            reason: td.reason,
        };
    }

    // 4. Missing-space split (e.g. "inthe" -> "in the").
    if req.allow_context_and_space_fixes {
        if let Some(td) = det.suggest_missing_space_typo(&keys, layout) {
            return EvaluateResponse {
                action: "typo".to_string(),
                kind: td.kind,
                from_text: td.from_text,
                to_text: td.to_text,
                replaces_prev_word: false,
                back_correct_count: 0,
                back_correct_words: Vec::new(),
                from_layout: layout.as_str().to_string(),
                to_layout: layout.as_str().to_string(),
                reason: td.reason,
            };
        }
    }

    EvaluateResponse::none(layout)
}

fn to_c_string(s: &str) -> *mut c_char {
    CString::new(s)
        .unwrap_or_else(|_| CString::new(s.replace('\0', "")).unwrap())
        .into_raw()
}

unsafe fn set_error(error_out: *mut *mut c_char, msg: &str) {
    if !error_out.is_null() {
        *error_out = to_c_string(msg);
    }
}

#[no_mangle]
pub unsafe extern "C" fn cotabby_retype_version() -> *mut c_char {
    to_c_string(env!("CARGO_PKG_VERSION"))
}

#[no_mangle]
pub unsafe extern "C" fn cotabby_retype_create(
    models_dir_utf8: *const c_char,
    ignore_words_json_utf8: *const c_char,
    error_out: *mut *mut c_char,
) -> *mut RetypeEngine {
    if !error_out.is_null() {
        *error_out = ptr::null_mut();
    }
    if models_dir_utf8.is_null() {
        set_error(error_out, "models_dir_utf8 is null");
        return ptr::null_mut();
    }
    let dir_str = match CStr::from_ptr(models_dir_utf8).to_str() {
        Ok(s) => s,
        Err(e) => {
            set_error(error_out, &format!("invalid UTF-8 in models_dir: {e}"));
            return ptr::null_mut();
        }
    };

    let mut ignore_words = FxHashSet::default();
    if !ignore_words_json_utf8.is_null() {
        if let Ok(s) = CStr::from_ptr(ignore_words_json_utf8).to_str() {
            if let Ok(list) = serde_json::from_str::<Vec<String>>(s) {
                for w in list {
                    let trimmed = w.trim().to_lowercase();
                    if !trimmed.is_empty() {
                        ignore_words.insert(trimmed);
                    }
                }
            }
        }
    }

    match LanguageDetector::load(Path::new(dir_str), 2, ignore_words) {
        Ok(detector) => Box::into_raw(Box::new(RetypeEngine { detector })),
        Err(e) => {
            set_error(error_out, &format!("failed to load retype models: {e}"));
            ptr::null_mut()
        }
    }
}

#[no_mangle]
pub unsafe extern "C" fn cotabby_retype_destroy(engine: *mut RetypeEngine) {
    if !engine.is_null() {
        drop(Box::from_raw(engine));
    }
}

#[no_mangle]
pub unsafe extern "C" fn cotabby_retype_free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        drop(CString::from_raw(ptr));
    }
}

#[no_mangle]
pub unsafe extern "C" fn cotabby_retype_evaluate_json(
    engine: *const RetypeEngine,
    request_json_utf8: *const c_char,
) -> *mut c_char {
    if engine.is_null() || request_json_utf8.is_null() {
        return ptr::null_mut();
    }
    let req_str = match CStr::from_ptr(request_json_utf8).to_str() {
        Ok(s) => s,
        Err(_) => return ptr::null_mut(),
    };
    let req: EvaluateRequest = match serde_json::from_str(req_str) {
        Ok(r) => r,
        Err(_) => return ptr::null_mut(),
    };
    let res = evaluate(&(*engine).detector, &req);
    match serde_json::to_string(&res) {
        Ok(json) => to_c_string(&json),
        Err(_) => ptr::null_mut(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::PathBuf;

    fn load_detector() -> LanguageDetector {
        let dir = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("models");
        LanguageDetector::load(&dir, 2, FxHashSet::default()).expect("models load")
    }

    fn base_req(word: &str) -> EvaluateRequest {
        EvaluateRequest {
            mode: "committed".to_string(),
            word: word.to_string(),
            prev_word: None,
            prev_context: Vec::new(),
            layout: Some("us".to_string()),
            enabled_layouts: vec!["us".to_string(), "il".to_string()],
            allow_typo_correction: true,
            allow_context_and_space_fixes: true,
            allow_layout_switch: false,
            prev_ambig_words: Vec::new(),
        }
    }

    #[test]
    fn fixes_ordinary_and_neural_typos() {
        let det = load_detector();
        for (ctx, input, expected) in [
            (vec!["I"], "teh", "the"),
            (vec!["this"], "wroks", "works"),
            (vec!["I"], "thik", "think"),
            (vec!["the"], "nueral", "neural"),
            (vec!["running"], "dialy", "daily"),
            (vec!["I", "am"], "updateing", "updating"),
            (vec!["I", "am"], "makeing", "making"),
            (vec!["I", "am"], "useing", "using"),
            (vec!["I", "am"], "createing", "creating"),
        ] {
            let mut req = base_req(input);
            req.prev_context = ctx.into_iter().map(str::to_string).collect();
            let res = evaluate(&det, &req);
            assert_eq!(res.action, "typo", "expected typo fix for {input}");
            assert_eq!(res.to_text, expected, "wrong fix for {input}");
        }
    }

    #[test]
    fn fixes_space_shift_and_contextual_omission() {
        let det = load_detector();
        let mut space_req = base_req("nthe");
        space_req.prev_word = Some("o".to_string());
        space_req.prev_context = vec!["also".to_string(), "ptal".to_string(), "o".to_string()];
        let space_res = evaluate(&det, &space_req);
        assert_eq!(space_res.action, "typo");
        assert!(space_res.replaces_prev_word);
        assert_eq!(space_res.to_text, "on the");

        let mut slve_req = base_req("slve?");
        slve_req.prev_word = Some("we".to_string());
        slve_req.prev_context = vec!["how".to_string(), "can".to_string(), "we".to_string()];
        let slve_res = evaluate(&det, &slve_req);
        assert_eq!(slve_res.action, "typo");
        assert!(!slve_res.replaces_prev_word);
        assert_eq!(slve_res.to_text, "solve?");
    }

    #[test]
    fn leaves_real_words_and_code_alone() {
        let det = load_detector();
        for word in ["working", "being", "seeing", "https://example.com", "user_id", "camelCase", "v2"] {
            let res = evaluate(&det, &base_req(word));
            assert_eq!(res.action, "none", "false positive on {word}: {res:?}");
        }
    }

    #[test]
    fn fixes_contextual_real_word_typo() {
        let det = load_detector();
        let mut req = base_req("you");
        req.prev_word = Some("ware".to_string());
        req.prev_context = vec!["where".to_string(), "ware".to_string()];
        let res = evaluate(&det, &req);
        assert_eq!(res.action, "typo");
        assert!(res.replaces_prev_word);
        assert_eq!(res.to_text, "are you");
    }

    #[test]
    fn detects_english_to_hebrew_layout_switch() {
        let det = load_detector();
        let mut req = base_req("akuo");
        req.allow_layout_switch = true;
        let res = evaluate(&det, &req);
        assert_eq!(res.action, "switch");
        assert_eq!(res.from_layout, "us");
        assert_eq!(res.to_layout, "il");
        assert_eq!(res.to_text, "שלום");
    }

    #[test]
    fn respects_layout_switch_toggle() {
        let det = load_detector();
        let mut req = base_req("akuo");
        req.allow_layout_switch = false;
        let res = evaluate(&det, &req);
        assert_ne!(res.action, "switch");
    }
}
