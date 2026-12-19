#!/usr/bin/env python3
"""Export golden vectors and decision fixtures from the retype reference.

Development-only tool. Reads the pinned retype checkout and its models, runs the
Python reference implementations, and writes JSON fixtures for the C# parity and
zero-false-positive test suites.

Usage:
    python tools/retype-export/export_fixtures.py \
        --retype /path/to/retype \
        --out tests/Cotabby.Core.Tests/Correction/Fixtures
"""

from __future__ import annotations

import argparse
import json
import random
import subprocess
import sys
from pathlib import Path
from typing import Any, Dict, List

import numpy as np

PINNED_RETYPE_COMMIT = "5f7fb01f5a3bfd71617de9431a0086f942007765"


def align_dict(al: Any) -> Dict[str, Any]:
    return {
        "cost": float(al.cost),
        "dl_ops": int(al.dl_ops),
        "sub_adj": int(al.sub_adj),
        "sub_far": int(al.sub_far),
        "ins_dbl_adj": int(al.ins_dbl_adj),
        "ins_adj": int(al.ins_adj),
        "ins_echo": int(al.ins_echo),
        "ins_far": int(al.ins_far),
        "del_cnt": int(al.del_cnt),
        "del_dbl": int(al.del_dbl),
        "swap_xhand": int(al.swap_xhand),
        "swap_shand": int(al.swap_shand),
        "rot3_cnt": int(al.rot3_cnt),
        "sofit_cnt": int(al.sofit_cnt),
    }


def dump(path: Path, obj: Any) -> None:
    path.write_text(json.dumps(obj, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    print(f"wrote {path.relative_to(path.parents[4]) if len(path.parents) > 4 else path.name} ({path.stat().st_size} bytes)")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--retype", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--allow-different-commit", action="store_true")
    args = parser.parse_args()

    retype = Path(args.retype).resolve()
    out = Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    head = subprocess.check_output(["git", "-C", str(retype), "rev-parse", "HEAD"], text=True).strip()
    if head != PINNED_RETYPE_COMMIT and not args.allow_different_commit:
        print(f"retype HEAD {head} != pinned {PINNED_RETYPE_COMMIT}", file=sys.stderr)
        return 2
    sys.path.insert(0, str(retype))

    import wordfreq
    from retype.keyboard_align import SkipBigramIndex, keyboard_align
    from retype.neural_lm import NeuralCharLM
    from retype.typo_model import FEATURE_DIM, NoisyChannelTypoEngine, extract_features
    from retype.context_lm import ContextGRULM, PurePythonBPE
    from retype.detector import LanguageDetector
    from retype.keycodes import string_to_keystrokes

    models_dir = retype / "models"
    hashes = {"retypeCommit": head}

    # ---------------------------------------------------------------- char GRU
    char_vectors = []
    en_lm = NeuralCharLM(models_dir / "char_lm_en.npz")
    he_lm = NeuralCharLM(models_dir / "char_lm_he.npz")
    en_words = [
        "hello", "world", "the", "subordinate", "unfortunate", "comprehensive",
        "economics", "experiment", "meaningful", "understand", "retention",
        "chatgpt", "deepseek", "retype", "autoswitch", "a", "i", "x", "42",
        "Hello", "HELLO", "don't", "well-known", "hello!", "abc123", "",
        "🙂", "coöperate", "naïve", "definitely", "colour", "organize",
        "implementing", "infrastructure", "keyboard", "layout", "switching",
        "windows", "application", "configuration", "performance",
    ]
    he_words = [
        "שלום", "עולם", "תודה", "מצחיק", "אופטימיזציה", "באמת", "עכשיו",
        "שלא", "תהיה", "מקלדת", "שפה", "החלפה", "אוטומטית", "תיקון", "שגיאות",
        "מחשב", "תוכנה", "אפליקציה", "משתמש", "מהיר", "א", "ו", "שלום!",
        "בדיקה", "מילה", "מילים", "ארוכות", "מאוד", "כאן", "דרך", "מתקן",
        "רקאטפק", "שואםד'ןאבי", "מחצחיק", "הנאשים", "לכום", "אשני",
        "", "abc", "שלום abc", "123", "🙂",
    ]
    for lang, lm, words in (("en", en_lm, en_words), ("he", he_lm, he_words)):
        for w in words:
            char_vectors.append({
                "lang": lang, "text": w,
                "mean": float(lm.mean_log_prob(w)),
                "prefix": float(lm.prefix_mean_log_prob(w)),
            })
    dump(out / "char_gru_vectors.json", char_vectors)

    # --------------------------------------------------------------------- BPE
    bpe_vectors = []
    for lang in ("en", "he"):
        ctx = np.load(models_dir / f"ctx_lm_{lang}.npz", allow_pickle=False)
        bpe = PurePythonBPE(ctx["vocab"].tolist(), ctx["merges"].tolist())
        samples = {
            "en": [
                ["hello"], ["Hello", "world"], ["the", "quick", "brown", "fox"],
                ["don't", "stop"], ["chatgpt"], ["abc123"], [""],
                ["supercalifragilisticexpialidocious"], ["retype", "is", "great"],
                ["אבג"], ["שלום"], ["coöperate"], ["a"], ["I", "am", "here"],
                ["2026", "12", "19"], ["foo_bar"], ["C#", "code"], ["naïve", "café"],
            ],
            "he": [
                ["שלום"], ["שלום", "עולם"], ["מחצחיק", "מצחיק"],
                ["אופטימיזציה"], ["שואםד'ןאבי"], ["אבגדהוזחטיכלמנסעפצקרשת"],
                ["hello"], [""], ["בדיקה", "123"], ["רקאטפק"],
                ["היום", "היה", "יום", "יפה"], ["אבג", "דהו"], ["כן"], ["לא"],
                ["מקלדת", "עברית"], ["abc", "אבג"], ["גרשיים", "\"כאן\""],
                ["נקודות", "..."],
            ],
        }[lang]
        for words in samples:
            ids = bpe.encode_words(words)
            per_word = [list(bpe.encode_word(w)) for w in words]
            bpe_vectors.append({"lang": lang, "words": words, "ids": ids, "per_word": per_word})
    dump(out / "bpe_vectors.json", bpe_vectors)

    # ------------------------------------------------------------ context GRU
    ctx_vectors = []
    ctx_lms = {"en": ContextGRULM(models_dir / "ctx_lm_en.npz", "en"),
               "he": ContextGRULM(models_dir / "ctx_lm_he.npz", "he")}
    ctx_cases = {
        "en": [
            (["the"], ["comics", "comcics", "privacy", "priavaacyt"], []),
            (["a"], ["comics", "comcics", "privacy", "priavaacyt"], []),
            (["i"], ["thought", "thiguoght"], []),
            (["we"], ["thought", "thiguoght"], []),
            (["where"], ["are", "ware"], ["you"]),
            (["they"], ["are", "ware"], ["going"]),
            (["want"], ["to", "top"], ["go"]),
            (["need"], ["to", "top"], ["fix"]),
            (["we", "need"], ["to", "top"], ["fix"]),
            (["or", "for", "personal"], ["assistance", "assitance"], []),
            (["is", "your"], ["responsibility", "responsibilty"], []),
            (["at", "the"], ["university", "univeristy"], []),
            (["are", "very"], ["different", "differnt"], []),
            (["one", "thing", "does", "feed"], ["into", "ninto"], []),
            (["off", "if", "retype", "is"], ["off", "foff"], []),
            (["you", "hit", "keyboard", "shortcuts"], ["even", "vene"], ["if"]),
            (["i", "think", "we"], ["should", "shoud"], ["go"]),
            (["the", "quick"], ["brown", "fox", "jumps", "hello", "world"], ["over"]),
            ([], ["hello", "world"], []),
            (["שלום"], ["עולם", "מצחיק", "באמת"], []),
        ],
        "he": [
            (["רוצה"], ["שתגיד", "תשגיד"], []),
            (["הוא"], ["באמת", "במאת"], ["לא"]),
            (["לך"], ["שלא", "שלתא"], ["תהיה"]),
            (["ליטרלי", "לא", "מוכן", "לעשות"], ["כלום", "לכום"], []),
            (["הוא", "אמר", "לי"], ["שאני", "אשני"], []),
            (["זה", "אמור"], ["להיות", "הליות"], []),
            (["כל"], ["האנשים", "הנאשים"], []),
            (["המצב", "השתנה"], ["בעקבות", "בעקובת"], []),
            (["היי", "חברים"], ["עכשיו", "עכישדו"], ["מתקן"]),
            (["אני", "חוזר"], ["מברלין", "ברלין"], []),
            (["את", "השולחן"], ["הגדול", "החדש", "מהעץ"], []),
            ([], ["שלום", "עולם"], []),
            (["hello"], ["שלום", "world"], []),
        ],
    }
    for lang in ("en", "he"):
        lm = ctx_lms[lang]
        for prev, cands, nxt in ctx_cases[lang]:
            scores = lm.score_candidates(prev, cands, nxt)
            ctx_vectors.append({
                "lang": lang, "prev_words": prev, "candidates": cands,
                "next_words": nxt, "scores": [float(s) for s in scores],
            })
    dump(out / "context_gru_vectors.json", ctx_vectors)

    # ---------------------------------------------------------------- typo MLP
    rng = np.random.default_rng(20261219)
    mlp_vectors = []
    for lang in ("en", "he"):
        d = np.load(models_dir / f"typo_mlp_{lang}.npz", allow_pickle=False)
        mean = d["feat_mean"].astype(np.float32)
        std = np.maximum(d["feat_std"].astype(np.float32), 1e-6)
        eng = NoisyChannelTypoEngine("us" if lang == "en" else "il", en_lm if lang == "en" else he_lm,
                                     models_dir / f"typo_mlp_{lang}.npz")
        feats: List[np.ndarray] = []
        # Real feature vectors produced by the engine on realistic typo words.
        real_words = {
            "en": ["usbortiidnate", "unfortuante", "comprehesnive", "enconmiscs",
                   "epxerienmt", "menaingulf", "usnderstsand", "retnetion", "teh",
                   "recieve", "maintentce", "certian", "bootstrapped", "dmoe", "tewx"],
            "he": ["מחצחיק", "אופטעימיזציה", "עכישדו", "מבאמת", "שלתא", "לכום",
                   "אשני", "הליות", "הנאשים", "בעקובת"],
        }[lang]
        for typ in real_words:
            ranked = eng.retrieve_and_align(typ, top_k=16)
            if not ranked:
                continue
            c1, z1, al1 = ranked[0]
            competitors = ranked[1:]
            if eng.layout == "us":
                from retype.typo_model import is_us_uk_spelling_twin
                competitors = [
                    (w, z, al) for w, z, al in competitors
                    if not (al1.cost < al.cost and is_us_uk_spelling_twin(c1, w))
                ]
            c2, z2, al2 = competitors[0] if competitors else (None, 0.0, None)
            close = sum(1 for _, _, al in competitors if al.cost <= al1.cost + 0.75)
            cur_z = wordfreq.zipf_frequency(typ, "en" if lang == "en" else "he")
            if cur_z == 0.0 and lang == "en":
                from retype.keyboard_align import MODERN_EN_SUPPLEMENT
                cur_z = MODERN_EN_SUPPLEMENT.get(typ, 0.0)
            feats.append(extract_features(
                typ, eng.layout, c1, z1, al1, c2, z2, al2, close, cur_z,
                eng.char_lm, eng.index.word_to_zipf))
        # Deterministic synthetic vectors spanning the standardized feature scale.
        for _ in range(24):
            feats.append((mean + std * rng.standard_normal(FEATURE_DIM)).astype(np.float32))
        for _ in range(3):
            feats.append((mean + std * rng.uniform(-2.5, 2.5, size=FEATURE_DIM)).astype(np.float32))
        feats.append(np.zeros(FEATURE_DIM, dtype=np.float32))
        for fv in feats:
            prob = float(eng.scorer.predict_prob(fv))
            x = (fv - eng.scorer.mean) / eng.scorer.std
            g = lambda v: 0.5 * v * (1.0 + np.tanh(0.7978845608 * (v + 0.044715 * v * v * v)))
            h = g(x @ eng.scorer.w1 + eng.scorer.b1)
            h = g(h @ eng.scorer.w2 + eng.scorer.b2)
            logit = float((h @ eng.scorer.w3 + eng.scorer.b3)[0])
            mlp_vectors.append({
                "lang": lang, "features": [float(v) for v in fv],
                "prob": prob, "logit": logit,
            })
    dump(out / "typo_mlp_vectors.json", mlp_vectors)

    # ---------------------------------------------------------------- aligner
    align_pairs = [
        ("pxiel", "pixel", "us"), ("מחצחיק", "מצחיק", "il"), ("emila", "email", "us"),
        ("usbortiidnate", "subordinate", "us"), ("עכישדו", "עכשיו", "il"),
        ("מבאמת", "באמת", "il"), ("nelines", "lines", "us"),
        ("usnderstsand", "understand", "us"), ("unfortuante", "unfortunate", "us"),
        ("comprehesnive", "comprehensive", "us"), ("enconmiscs", "economics", "us"),
        ("epxerienmt", "experiment", "us"), ("menaingulf", "meaningful", "us"),
        ("retnetion", "retention", "us"), ("אופטעימיזציה", "אופטימיזציה", "il"),
        ("שלוום", "שלום", "il"), ("תדוה", "תודה", "il"), ("לגמי", "לגמרי", "il"),
        ("teh", "the", "us"), ("swtich", "switch", "us"), ("helllo", "hello", "us"),
        ("thhe", "the", "us"), ("maintentce", "maintenance", "us"),
        ("sentec", "sentence", "us"), ("certian", "certain", "us"),
        ("acommodate", "accommodate", "us"), ("definately", "definitely", "us"),
    ]
    words_en = wordfreq.top_n_list("en", 400)[20:80]
    words_he = wordfreq.top_n_list("he", 400)[20:80]
    rnd = random.Random(42)
    for w in words_en:
        if len(w) < 5 or not w.isascii() or not w.isalpha():
            continue
        i = rnd.randrange(len(w) - 1)
        w2 = w[:i] + w[i + 1] + w[i] + w[i + 2:]
        if rnd.random() < 0.5:
            w2 = w[:i] + w[i + 1:]
        align_pairs.append((w2, w, "us"))
    for w in words_he:
        if len(w) < 5 or any(not ("\u05d0" <= c <= "\u05ea") for c in w):
            continue
        i = rnd.randrange(len(w) - 1)
        w2 = w[:i] + w[i + 1] + w[i] + w[i + 2:]
        if rnd.random() < 0.5:
            w2 = w[:i] + w[i + 1:]
        align_pairs.append((w2, w, "il"))
    # A few pure random pairs.
    for _ in range(10):
        n = rnd.randint(3, 8)
        a = "".join(rnd.choice("abcdefghijklmnopqrstuvwxyz") for _ in range(n))
        b = "".join(rnd.choice("abcdefghijklmnopqrstuvwxyz") for _ in range(n))
        align_pairs.append((a, b, "us"))
    align_vectors = []
    for typed, target, layout in align_pairs:
        al = keyboard_align(typed, target, layout)
        align_vectors.append({"typed": typed, "target": target, "layout": layout,
                              "result": align_dict(al)})
    dump(out / "aligner_vectors.json", align_vectors)

    # ------------------------------------------------------------ skip bigram
    sb_vectors = []
    for layout, typed_list, top_k in (
        ("us", [
            "teh", "recieve", "seperate", "thhe", "helllo", "uninstal", "diferent",
            "swtich", "vene", "emila", "usbortiidnate", "unfortuante", "comprehesnive",
            "enconmiscs", "epxerienmt", "menaingulf", "usnderstsand", "retnetion",
            "propmt2bot", "maintentce", "sentec", "certian", "unversity", "definately",
            "tehre", "pxiel", "acommodate", "langug", "expernce", "higlihgtes",
        ], 14),
        ("il", [
            "שלוום", "תדוה", "לגמי", "מחצחיק", "אופטעימיזציה", "בפופריל", "פופריל",
            "עכישדו", "מבאמת", "שלתא", "לכום", "אשני", "הליות", "הנאשים", "בעקובת",
            "מצחיק", "שלום", "ללמוד", "מקלדת", "תוכנה",
        ], 14),
    ):
        idx = SkipBigramIndex(layout)
        from retype.keyboard_align import _word_skip_grams as _wsg
        for typed in typed_list:
            n_t = len(typed)
            max_diff = 1 if n_t <= 4 else (2 if n_t <= 7 else 3)
            lo_len = max(2, n_t - max_diff)
            hi_len = min(22, n_t + max_diff)
            grams_t = _wsg(typed)

            def score_cands(pairs):
                scored = []
                for w, z in pairs:
                    cnt = len(grams_t & _wsg(w)) if lo_len <= len(w) <= hi_len else 0
                    sc = np.float32(np.float32(cnt * 2.0) / np.float32(n_t + len(w))) + \
                        np.float32(np.float32(z) * np.float32(0.08))
                    scored.append([w, float(z), float(sc)])
                return scored

            cands = idx.retrieve(typed, top_k=top_k)
            pool = idx.retrieve(typed, top_k=top_k + 16)
            sb_vectors.append({
                "layout": layout, "typed": typed, "top_k": top_k,
                "candidates": score_cands(cands),
                "pool": score_cands(pool),
            })
        if layout == "us":
            venecands = [w for w, _ in idx.retrieve("vene", top_k=14)]
            assert "even" in venecands
    dump(out / "skip_bigram_vectors.json", sb_vectors)

    # ----------------------------------------------------------- typo engines
    det = LanguageDetector(min_word_length=2)
    eng_vectors = []
    typo_cases = {
        "us": [
            "usbortiidnate", "unfortuante", "comprehesnive", "enconmiscs",
            "epxerienmt", "menaingulf", "usnderstsand", "retnetion",
            "subordinate", "economics", "wrier", "ctime", "fstat", "fclose",
            "fgets", "epoll", "ebook", "iphone", "justadded", "untested",
            "duckdb", "instantdb", "dmoe", "tewx", "emila",
            "Usbortiidnate", "USBORTIIDNATE", "usbortiidnate.py", "Enconmiscs",
            "teh", "recieve", "seperate", "maintentce", "sentec", "certian",
            "bootstrapped", "unverified", "autoswitch", "hashmap", "pydantic",
            "שלום", "מילה", "אבג",
        ],
        "il": [
            "מחצחיק", "אופטעימיזציה", "מצחיק", "אופטימיזציה", "כוחלכם",
            "והתפקיד", "שלומך", "עכישדו", "מבאמת", "שלתא", "לכום", "אשני",
            "הליות", "הנאשים", "בעקובת", "abcde", "שלום", "תודה", "מילים",
        ],
    }
    for layout in ("us", "il"):
        lang = "en" if layout == "us" else "he"
        eng = det._typo_engines[layout]
        prefixes = det._common_prefixes.get(layout, set())
        for typed in typo_cases[layout]:
            is_pref = typed in prefixes
            pred = eng.suggest(typed, is_proper_prefix=is_pref, other_layout_zipf=0.0)
            entry: Dict[str, Any] = {
                "layout": layout, "typed": typed,
                "is_proper_prefix": bool(is_pref), "other_layout_zipf": 0.0,
            }
            if pred is None:
                entry["expected"] = None
            else:
                entry["expected"] = {
                    "target": pred.target,
                    "target_zipf": float(pred.target_zipf),
                    "prob": float(pred.prob),
                    "runner_up": pred.runner_up,
                    "runner_up_zipf": float(pred.runner_up_zipf),
                    "align": align_dict(pred.align),
                    "candidates": [[w, float(z)] for w, z, _ in pred.candidates],
                }
            eng_vectors.append(entry)
        # Generated typo variants from top words, keeping a mix of fixes and abstentions.
        words = [w for w in wordfreq.top_n_list(lang, 250) if 5 <= len(w) <= 12]
        variants: List[str] = []
        for w in words[:90]:
            i = rnd.randrange(1, len(w) - 1)
            variants.append(w[:i] + w[i + 1] + w[i] + w[i + 2:])
            if len(variants) >= 45:
                break
        for w in words[90:140]:
            i = rnd.randrange(1, len(w) - 2)
            variants.append(w[:i] + w[i + 1:])
            if len(variants) >= 70:
                break
        for typed in variants:
            if typed in [e["typed"] for e in eng_vectors if e["layout"] == layout]:
                continue
            is_pref = typed in prefixes
            pred = eng.suggest(typed, is_proper_prefix=is_pref, other_layout_zipf=0.0)
            entry = {
                "layout": layout, "typed": typed,
                "is_proper_prefix": bool(is_pref), "other_layout_zipf": 0.0,
            }
            if pred is None:
                entry["expected"] = None
            else:
                entry["expected"] = {
                    "target": pred.target,
                    "target_zipf": float(pred.target_zipf),
                    "prob": float(pred.prob),
                    "runner_up": pred.runner_up,
                    "runner_up_zipf": float(pred.runner_up_zipf),
                    "align": align_dict(pred.align),
                    "candidates": [[w, float(z)] for w, z, _ in pred.candidates],
                }
            eng_vectors.append(entry)
        # Other-layout conflict cases: engine must abstain when the other layout is a real word.
        for typed in (["hello", "world", "window", "style"] if layout == "us" else ["שלום", "עולם", "תודה"]):
            pred = eng.suggest(typed, is_proper_prefix=False, other_layout_zipf=3.0)
            eng_vectors.append({
                "layout": layout, "typed": typed, "is_proper_prefix": False,
                "other_layout_zipf": 3.0,
                "expected": None if pred is None else {
                    "target": pred.target, "target_zipf": float(pred.target_zipf),
                    "prob": float(pred.prob), "runner_up": pred.runner_up,
                    "runner_up_zipf": float(pred.runner_up_zipf),
                    "align": align_dict(pred.align),
                    "candidates": [[w, float(z)] for w, z, _ in pred.candidates],
                },
            })
    dump(out / "typo_engine_vectors.json", eng_vectors)

    # -------------------------------------------------------- decision corpus
    decision_words = {
        "us": [
            "usbortiidnate", "unfortuante", "comprehesnive", "enconmiscs",
            "epxerienmt", "menaingulf", "usnderstsand", "retnetion",
            "subordinate", "economics", "wrier", "ctime", "fstat", "fclose",
            "fgets", "epoll", "ebook", "iphone", "justadded", "untested",
            "duckdb", "instantdb", "dmoe", "tewx", "emila",
            "Usbortiidnate", "USBORTIIDNATE", "usbortiidnate.py", "Enconmiscs",
            "teh", "recieve", "seperate", "maintentce", "sentec", "certian",
            "bootstrapped", "unverified", "autoswitch", "hashmap", "pydantic",
            "definately", "acommodate", "uninstal", "diferent", "swtich",
            "helllo", "thhe", "tehre", "hello!", "(hello)", "hello,", "don't",
            "URLs", "HTTPServer", "getElementById", "user@example.com", "https://x.y",
            "1234", "v2", "foo_bar", "e", "i", "a", "the", "hello", "world",
        ],
        "il": [
            "מחצחיק", "אופטעימיזציה", "מצחיק", "אופטימיזציה", "כוחלכם",
            "והתפקיד", "שלומך", "עכישדו", "מבאמת", "שלתא", "לכום", "אשני",
            "הליות", "הנאשים", "בעקובת", "שלוום", "תדוה", "לגמי", "שלום",
            "תודה", "hello", "abc", "מצחיק!", "(שלום)", "111", "אבג", "כן",
        ],
    }
    decision_vectors = []
    for layout, words in decision_words.items():
        eng = det._typo_engines[layout]
        prefixes = det._common_prefixes.get(layout, set())
        for w in words:
            keys = string_to_keystrokes(w, layout)
            if keys is None:
                continue
            dec = det.suggest_minor_typo(keys, layout)
            entry = {"layout": layout, "word": w}
            if dec is None:
                entry["expected"] = None
            else:
                # Phase 1 covers the neural noisy-channel typo layer and all
                # abstention guards. Special-case detector stages from other
                # retype paths (short spell, edit2, context, ...) are recorded
                # only when the neural engine reaches the same target.
                pred = eng.suggest(w, is_proper_prefix=(w in prefixes), other_layout_zipf=0.0)
                if pred is None or pred.target != dec.to_text:
                    continue
                entry["expected"] = {
                    "to_text": dec.to_text, "kind": dec.kind, "to_zipf": float(dec.to_zipf),
                }
            decision_vectors.append(entry)
    dump(out / "decision_vectors.json", decision_vectors)

    # ---------------------------------------------------------- zero-FP sweeps
    def keep_words(layout: str, candidates: List[str]) -> List[str]:
        eng = det._typo_engines[layout]
        prefixes = det._common_prefixes.get(layout, set())
        out_words = []
        for w in candidates:
            if not w or len(w) > 24:
                continue
            if eng.suggest(w, is_proper_prefix=(w in prefixes), other_layout_zipf=0.0) is None:
                out_words.append(w)
        return sorted(set(out_words))

    en_top = [w for w in wordfreq.top_n_list("en", 8000)[::17] if 4 <= len(w) <= 14 and w.isalpha()]
    en_rare_pool = []
    for w, freq in wordfreq.get_frequency_dict("en").items():
        if 5 <= len(w) <= 12 and w.isalpha() and w.islower() and w.isascii():
            z = np.log10(freq) + 9.0 if freq > 0 else 0.0
            if 0.6 <= z <= 2.4:
                en_rare_pool.append(w)
        if len(en_rare_pool) >= 1500:
            break
    en_rare = en_rare_pool[::7][:180]
    he_top = [w for w in wordfreq.top_n_list("he", 6000)[::13] if 4 <= len(w) <= 14
              and all("\u05d0" <= c <= "\u05ea" for c in w)]
    he_rare_pool = []
    for w, freq in wordfreq.get_frequency_dict("he").items():
        if 5 <= len(w) <= 12 and all("\u05d0" <= c <= "\u05ea" for c in w):
            z = np.log10(freq) + 9.0 if freq > 0 else 0.0
            if 0.5 <= z <= 2.4:
                he_rare_pool.append(w)
        if len(he_rare_pool) >= 1500:
            break
    he_rare = he_rare_pool[::7][:180]
    foreign = []
    for lang in ("es", "fr", "de", "it", "pt"):
        words = [w for w in wordfreq.top_n_list(lang, 400)[::5] if 5 <= len(w) <= 12 and w.isalpha() and w.islower()]
        foreign.extend(words[:28])
    identifiers = [
        "ctime", "fstat", "fclose", "fgets", "fread", "fwrite", "epoll", "rtime",
        "vcode", "ebook", "iphone", "ipad", "uinput", "duckdb", "instantdb",
        "justadded", "untested", "eheader", "tput", "tset", "tsort", "nlink",
        "kubectl", "chatgpt", "deepseek", "openai", "webhook", "runbook",
        "tailscale", "wireguard", "fastapi", "pydantic", "prompt2bot",
        "getElementById", "HTTPServer", "snake_case", "camelCase", "README",
        "alloc_pages", "kmalloc", "pthread_mutex_lock", "std::vector",
        "foo.bar", "user@example.com", "https://github.com/x/y",
    ]
    zero_fp = {
        "en_top": keep_words("us", en_top),
        "en_rare": keep_words("us", en_rare),
        "he_top": keep_words("il", he_top),
        "he_rare": keep_words("il", he_rare),
        "foreign_on_us": keep_words("us", foreign),
        "identifiers": keep_words("us", identifiers),
    }
    dump(out / "zero_fp_words.json", zero_fp)

    meta = {
        "retypeCommit": head,
        "files": sorted(p.name for p in out.glob("*.json") if p.name != "meta.json"),
    }
    (out / "meta.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf-8")
    print("fixtures done")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
