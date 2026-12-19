# Retype neural correction — Phase 0 and Phase 1 implementation notes

Branch: `feat/retype-neural-correction` · Base: `main` @ `c380fcf` · Reference: `pupontech/retype` @ `5f7fb01f5a3bfd71617de9431a0086f942007765` · wordfreq 3.1.1

This document records what was implemented from
[`retype-neural-correction-architecture.md`](retype-neural-correction-architecture.md) in
Phases 0 and 1, the decisions taken on the open questions, and what remains for Phases 2–4.

## Shipped

### Phase 0 — Foundations

- **Dev-only exporter** (`tools/retype-export/`):
  - `cbin.py` writer and `export_models.py` produce `en/` and `he/` resources under
    `src/Cotabby.Core/Resources/Correction/`: `char_lm.cbin`, `typo_mlp.cbin`, `ctx_lm.cbin`
    (int8 weights + row scales, dequantized on load), and `wordfreq.cbin.gz` (skip-bigram index
    vocabulary with unrounded Zipf scores, rounded wordfreq Zipf table with the modern English
    supplement folded in, and prefix/common-prefix sets).
  - `manifest.json` pins `schemaVersion`, format, retype commit, wordfreq version, byte sizes
    and SHA-256 for every generated file; `NOTICE.md` carries the retype MIT license and
    wordfreq Apache-2.0/CC-BY-SA-4.0 attribution.
  - `export_fixtures.py` generated golden vectors and decision fixtures under
    `tests/Cotabby.Core.Tests/Correction/Fixtures/`.
- **CBin reader** (`Correction/Models/CBinReader.cs`): magic/version/section table, explicit
  dtype and dims validation, string tables, transparent gzip decoding.
- **Pure C# model runtime** (`Correction/Models/`):
  - `CharacterGruModel` (CharGRU with bounded caches, `MeanLogProb` / `PrefixMeanLogProb`),
    `TypoMlpModel` (32→64→32→1 GELU MLP + threshold), `BpeTokenizer`, and
    `ContextGruLanguageModel` (BPE + 2-layer int8 GRU + LayerNorm + tied output head).
  - `LinearAlgebra` (SIMD `Vector<float>` dot/MatVec with float32 accumulation).
  - `CorrectionModelSet` lazy per-language background loader with cold-safe `IsReady`;
    the ContextGRU model loads lazily on first use.
- **Keyboard event enrichment** (`Input/KeyboardEvent.cs`, `Win32/Input/KeyboardHook.cs`):
  `ScanCode`, `IsExtended`, and `TimestampTicks` (`Stopwatch.GetTimestamp()` in the hook
  callback), with defaults keeping existing callers/tests compiling. (The hook already
  delivers key-up events.)
- **Layout contract and Win32 implementation**:
  - `Input/IKeyboardLayoutService.cs`, `Correction/Data/LayoutCodes.cs` (HKL primary language
    ID → `us`/`il`), and `Correction/Data/PhysicalKeymap.cs` (set-1 scan code + Shift → char
    for US and Israeli Hebrew, rendering and reverse mapping).
  - `Win32/Input/WindowsKeyboardLayoutService.cs` using `GetKeyboardLayoutList`,
    `GetKeyboardLayout`, `GetForegroundWindow`/`GetWindowThreadProcessId`, and
    `PostMessageW(WM_INPUTLANGCHANGEREQUEST)` with poll + settle + timeout, matching retype's
    `platform_win.py`. Interop declarations added to `NativeMethods.cs`.
- **Golden-vector tests** (`tests/Cotabby.Core.Tests/Correction/ModelGoldenTests.cs`):
  CharGRU mean/prefix, BPE IDs, ContextGRU candidate log-probs, TypoMLP logit/probability,
  resource manifest checksums, lazy model-set loading, corrupt-file rejection.
- **Benchmark harness** (`tools/Cotabby.Tools.CorrectionBench`), added to the solution.

### Phase 1 — Neural typos (English and Hebrew)

- **Engine ports** (`Correction/Engine/`):
  - `KeyboardAligner` — exact weighted Damerau-Levenshtein DP with physical key distances,
    hand-aware swap costs, Hebrew final-form substitutions, and 3-char cyclic rollover.
  - `FrequencyLexicon` + `SkipBigramIndex` — exported vocabulary, length-bucketed skip-bigram
    retrieval with exact DL=1/rot3 recall, same candidate reservation/backfill as retype.
  - `TypoFeatureExtractor` + `TypoEngine` — 32 features, missing-space/morphology guards,
    US/UK spelling-twin guard, `Predict` and zero-FP gated `Suggest` (threshold, Zipf delta,
    DL restrictions, far-edit guard, proper-prefix/other-layout guards).
  - `WordDecision` + `WordDecisionEngine` — immutable `Keep` / `TypoFix` / `SwitchLayout` /
    `BackCorrect` decisions with retype's casing, script, punctuation, elongation, dotted
    token, proper-prefix and other-layout guards; outer punctuation is preserved in `ToText`.
- **Advisor integration**:
  - `ICorrectionAdvisor` / `CorrectionAdvice` / `CorrectionDecision` / `CorrectionSettings`
    in `Correction/`; `CorrectionAdvisor` composes the retype engine with the existing
    SymSpell `TypoCorrectionAdvisor` (which also implements the interface).
  - One authority per language: for English/Hebrew, when neural corrections are enabled and
    that layout's engine is ready, retype's decision is final — a `Keep` returns `Proceed`
    instead of letting SymSpell disagree. Other languages, neural corrections turned off, or
    models loading/failed use SymSpell as before.
  - `SuggestionCoordinator.HandleTypoAsync` generalized to `HandleCorrectionAsync`; the
    existing overlay offer/accept and automatic-fix paths are reused unchanged.
  - Settings: `AppSettings.NeuralCorrections` (default **true**) plus
    `AutomaticLayoutSwitching` / `OfferLayoutSwitches` (default true, not yet consumed by a
    Phase 2 engine); `WritingPane` gained a "Neural Typo Corrections" toggle; `AppHost`
    wires `RetypeCorrectionEngine` (background start) + `CorrectionAdvisor`.

## Decisions on the open questions (§10)

1. **Default-on for neural typos** with an opt-out setting and SymSpell fallback while the
   models load or if they fail; conservative because retype's calibration is strictly
   zero-false-positive by design. The toggle lets a user turn it off per machine.
2. **Layout switching defaults** are recorded in settings as `true` per the architecture
   sketch, but no Phase 2 engine is wired yet, so nothing switches layouts in this branch.
   Terminal exclusion and default-on validation remain open for Phase 2.
3. **SymSpell remains the fallback** for English/Hebrew when neural corrections are disabled
   or the retype resources are not ready or failed to load.
4. Correction counters/tray stats are Phase 4.

## Verification

All new tests run on Linux with .NET SDK 9.0.321:

- `Cotabby.Core.Tests` (Release): **2,508 passed, 4 failed**, where the 4 failures are the
  pre-existing `DateMacroEvaluatorTests` / `MacroReferenceCatalogTests` locale failures on this
  Linux machine (`"12:00 PM"` vs narrow no-break space before PM), identical to the baseline
  before this branch. All 7 golden-vector tests, 9 engine parity tests, 11 advisor tests, 7
  layout/keyboard-event tests, and 4 coordinator neural-correction tests pass.
- Parity fixtures imported from retype cover: 90+ CharGRU vectors, 18 BPE cases, 33 ContextGRU
  cases, 78 TypoMLP vectors (real + synthetic), 48+ aligner vectors, 50 skip-bigram queries,
  145 typo-engine cases (27 fixes / 118 abstentions), 75 decision-corpus cases, and zero-FP
  sweeps over 1,362 safe words (English/Hebrew top & rare words, foreign words, identifiers).
- `Cotabby.Win32` and `Cotabby.App` compile with `-p:EnableWindowsTargeting=true`:
  0 warnings, 0 errors (WPF UI is not runnable on Linux).
- Benchmark (`dotnet run --project tools/Cotabby.Tools.CorrectionBench -c Release`, Linux):
  - Cold model + both skip-bigram index builds: ~0.74–1.1 s (background).
  - CharGRU `mean_log_prob`: en 0.41 ms, he 0.17 ms (budget ≤ 0.5 ms).
  - Typo gate decision (full `WordDecisionEngine`): en 2.39 ms, he 0.71 ms
    (budget ≤ 4 ms; total typical ≤ 5 ms).
  - ContextGRU 5-candidate pass: 3.38 ms (budget ≤ 5 ms).
  - Memory after GC: ~103 MB managed heap / ~289 MB working set for both languages loaded.
    This is above the architecture's ~40 MB risk-mitigation target (the two wordfreq maps and
    both skip-bigram indexes dominate); shrinking the lexicon/index representation is a
    tracked follow-up, not a correctness issue.

## Not yet implemented (Phases 2–4)

- Phase 2: `CorrectionInputTracker` / word buffer / completed-word chain, `LayoutSwitchEngine`
  (whole-word `us` ↔ `il` detection with retype guards), coordinator `SwitchTo` +
  `ReplaceAsync` apply flow and overlay card, installed-layout hint and settings rows,
  `ForegroundTarget` verification, coordinator fake-layout-service tests.
- Phase 3: ContextGRU resolver port (`ContextTypoResolver`), missing-space/space-shift/pre-typo
  variants, multi-word back-correction, mid-word/idle switching behind flags.
- Phase 4: persistent correction counters, tray/dashboard stats. The release workflow still needs the copy/required-file update for the correction notes, third-party notices, license, and `Resources/Correction`; that workflow edit could not be pushed with the current GitHub token (missing `workflow` scope), so the locally built release ZIP adds those files during packaging.
- Windows manual verification matrix (layout read/switch with US+Hebrew installed, real apps,
  terminals, IMEs, secured fields) has not been run in this environment.
