# Retype neural correction: Phase 0 and Phase 1

Branch `feat/retype-neural-correction`, based on `main` at `c380fcf`. The reference is
`pupontech/retype` at commit `5f7fb01f5a3bfd71617de9431a0086f942007765`, with wordfreq 3.1.1.

This note records what was built from
[`retype-neural-correction-architecture.md`](retype-neural-correction-architecture.md), the
choices made on the open questions in section 10, and what is left for Phases 2 to 4.

## Phase 0: foundations

The converter lives in `tools/retype-export/`. `cbin.py` defines the CBin container and
`export_models.py` writes the `en/` and `he/` resources under
`src/Cotabby.Core/Resources/Correction/`. Each language gets `char_lm.cbin`,
`typo_mlp.cbin`, `ctx_lm.cbin` (int8 weights and row scales, dequantized when loaded), and
`wordfreq.cbin.gz`. The last file holds the skip-bigram vocabulary with unrounded Zipf
scores, the rounded wordfreq Zipf table with the modern English supplement already merged in,
and the prefix and common-prefix sets.

`manifest.json` records the schema version, format, retype commit, wordfreq version, byte
size, and SHA-256 for every generated file. `NOTICE.md` holds the retype MIT license and the
wordfreq Apache-2.0 and CC-BY-SA-4.0 attribution. `export_fixtures.py` produced the golden
vectors and decision fixtures under `tests/Cotabby.Core.Tests/Correction/Fixtures/`.

On the C# side, `Correction/Models/CBinReader.cs` reads the container, checks magic, version,
section types and shapes, reads string tables, and decompresses gzip files when the input
starts with the gzip header.

The model runtime is in `Correction/Models/`:

- `CharacterGruModel` implements the character GRU with `MeanLogProb` and
  `PrefixMeanLogProb`, backed by bounded caches.
- `TypoMlpModel` implements the 32 to 64 to 32 to 1 GELU network and its threshold.
- `BpeTokenizer` ports the Metaspace BPE encoder.
- `ContextGruLanguageModel` implements the BPE tokenizer, two-layer int8 GRU, LayerNorm, and
  tied output head.
- `LinearAlgebra` holds the float32 vector and matrix helpers.
- `CorrectionModelSet` loads each language on a background task and reports `IsReady` only
  once that layout is usable. The context model itself loads on first access.

`KeyboardEvent` now carries `ScanCode`, `IsExtended`, and `TimestampTicks`, with defaults so
existing callers still compile. `KeyboardHook` fills them in the hook callback; the timestamp
comes from `Stopwatch.GetTimestamp()`.

Layout reading and switching start with `Input/IKeyboardLayoutService.cs`. `LayoutCodes`
maps the Windows HKL primary language ID to `us` or `il`, and `PhysicalKeymap` maps set-1
scan codes plus Shift to characters for US and Israeli Hebrew. `WindowsKeyboardLayoutService`
uses `GetKeyboardLayoutList`, `GetKeyboardLayout`, `GetForegroundWindow`,
`GetWindowThreadProcessId`, and `PostMessageW` with `WM_INPUTLANGCHANGEREQUEST`, then polls
for the active layout with a settle delay and timeout. The interop entries are in
`NativeMethods.cs`.

`tests/Cotabby.Core.Tests/Correction/ModelGoldenTests.cs` checks CharGRU mean and prefix
scores, BPE token IDs, ContextGRU candidate log-probabilities, and TypoMLP logits and
probabilities against the Python output. It also verifies the resource manifest checksums,
the lazy model set, and rejection of corrupt files. The benchmark is the console project
`tools/Cotabby.Tools.CorrectionBench`, added to `Cotabby.sln`.

## Phase 1: neural typos in English and Hebrew

The engine ports live in `Correction/Engine/`:

- `KeyboardAligner` ports the weighted Damerau-Levenshtein DP, including physical key
  distances, hand-aware transposition costs, Hebrew final-form substitutions, and
  three-character rollover.
- `FrequencyLexicon` and `SkipBigramIndex` load the exported vocabulary and run the
  length-bucketed skip-bigram lookup with exact DL=1 and rollover recall, the same candidate
  reservation, and the same backfill order as retype.
- `TypoFeatureExtractor` and `TypoEngine` build the 32 features, apply the missing-space and
  morphology guards and the US/UK spelling-twin guard, and expose `Predict` and the
  zero-false-positive `Suggest` gate (threshold, Zipf delta, edit limits, far-edit guard,
  proper-prefix and other-layout checks).
- `WordDecision` and `WordDecisionEngine` return immutable `Keep`, `TypoFix`, `SwitchLayout`,
  or `BackCorrect` decisions. The engine applies retype's casing, script, punctuation,
  elongation, dotted-token, proper-prefix, and other-layout guards, and keeps outer
  punctuation in `ToText`.
- `DeterministicTypoStages` ports the deterministic part of retype's `suggest_minor_typo`
  that runs before the neural gate: the curated English misspelling table, single-character
  repetition, adjacent transposition, the three-character missing-double-letter recovery and
  single-character omission, with retype's Zipf, competitor-gap and character-LM thresholds.
  The neural gate remains the last stage, so its golden-vector parity and the
  zero-false-positive posture are unchanged.

`Correction/` now has `ICorrectionAdvisor`, `CorrectionAdvice`, `CorrectionDecision`, and
`CorrectionSettings`. `CorrectionAdvisor` combines the retype engine with the existing
SymSpell `TypoCorrectionAdvisor`, which also implements the advisor interface.

Once the retype engine for a language is ready and neural corrections are enabled, its
decision is final for English and Hebrew. A `Keep` becomes `Proceed`; SymSpell does not get a
second vote on the same word. Other languages, the case where neural corrections are off, and
the period while models load or after a load failure all go through SymSpell as before.

`SuggestionCoordinator.HandleTypoAsync` is now `HandleCorrectionAsync`. The existing overlay
offer, accept key, and automatic-fix paths are reused without changes.

`AppSettings` gains `NeuralCorrections` (default true), plus `AutomaticLayoutSwitching` and
`OfferLayoutSwitches` (both default true but not consumed until Phase 2 exists).
`WritingPane` has a "Neural Typo Corrections" toggle. `AppHost` creates and starts
`RetypeCorrectionEngine` in the background and passes a `CorrectionAdvisor` to the
coordinator.

## Choices on the open questions

1. Neural typos are on by default, with a setting to turn them off. SymSpell remains the
   fallback while the model resources load, when they are disabled, or when loading fails.
2. `AutomaticLayoutSwitching` and `OfferLayoutSwitches` are stored in settings with the
   default from the architecture sketch, but no code reads them yet. Nothing switches layouts
   in this branch. Terminal exclusion and the default-on rollout for layout switching are
   still open for Phase 2.
3. SymSpell stays as the fallback for English and Hebrew when the retype resources are not
   available.
4. Correction counters and tray statistics are still Phase 4 work.

## Verification

Core tests ran on Linux with .NET SDK 9.0.321. The Release run passed 2,508 tests and failed
4. Those 4 failures are the existing `DateMacroEvaluatorTests` and
`MacroReferenceCatalogTests` locale checks (`"12:00 PM"` against a narrow no-break space
before PM), and they fail the same way on the untouched baseline. The new tests cover 7
golden-vector cases, 9 engine parity cases, 11 advisor cases, 7 layout and keyboard-event
cases, and 4 coordinator neural-correction cases.

The parity fixtures from retype cover 90+ CharGRU vectors, 18 BPE cases, 33 ContextGRU cases,
78 TypoMLP vectors (real and synthetic), 48+ aligner vectors, 50 skip-bigram queries, 145
typo-engine cases (27 fixes and 118 abstentions), 75 decision-corpus cases, and zero-FP
sweeps over 1,362 safe words from English and Hebrew top and rare lists, foreign-language
words, and code identifiers.

`Cotabby.Win32` and `Cotabby.App` compile with `-p:EnableWindowsTargeting=true` with 0
warnings and 0 errors. The WPF interface itself cannot run on Linux.

Benchmark results from `dotnet run --project tools/Cotabby.Tools.CorrectionBench -c Release`
on Linux:

- Cold model and both skip-bigram index builds: about 0.7 to 1.1 seconds, on a background
  task.
- CharGRU `mean_log_prob`: 0.41 to 0.52 ms in English, 0.15 to 0.17 ms in Hebrew (budget
  0.5 ms or less; the English figure is close to the budget and varies with machine load).
- Typo gate decision through `WordDecisionEngine`: 2.1 to 2.7 ms in English, 0.5 to 0.7 ms
  in Hebrew (budget 4 ms or less; typical total 5 ms or less).
- ContextGRU pass with 5 candidates: about 3.1 to 3.4 ms (budget 5 ms or less).
- Memory after GC: about 103 MB managed heap and 282 to 289 MB working set with both
  languages loaded. This is above the 40 MB target in the architecture's risk table. The two
  wordfreq maps and both skip-bigram indexes take most of it, and shrinking them is a
  follow-up rather than a correctness issue.

## Work left for Phases 2 to 4

- Phase 2: `CorrectionInputTracker`, word buffer, and completed-word chain; the
  `LayoutSwitchEngine` for whole-word `us` to `il` and `il` to `us` detection with retype's
  guards; coordinator `SwitchTo` plus `ReplaceAsync` apply flow and overlay card; the
  installed-layout hint and settings rows; `ForegroundTarget` checks; coordinator tests with
  a fake layout service.
- Phase 3: the `ContextTypoResolver` port, missing-space/space-shift variants, multi-word
  back-correction, and mid-word or idle switching behind flags. The single-edit deterministic
  stages (misspellings, repetition, transposition and omission) are now in
  `DeterministicTypoStages`; the remaining detector-specific validity and acronym lists are
  still outstanding.
- Phase 4: persistent correction counters and tray or dashboard stats. The release workflow
  still needs the copy and required-file update for the correction notes, third-party
  notices, license, and `Resources/Correction`. That workflow edit could not be pushed with
  the current GitHub token because it lacks `workflow` scope, so the locally built release ZIP
  adds those files during packaging.
- The Windows manual matrix has not been run here: layout read and switch with US and Hebrew
  installed, Notepad, browsers, Electron, Word, VS Code, terminals, Alt+Shift switching, fast
  typing, password fields, and CJK IMEs.
