# Retype neural correction engine inside Cotabby — architecture and delivery plan

Status: Phase 0 and Phase 1 implemented on `feat/retype-neural-correction` (see [implementation notes](retype-neural-correction-phase-0-1.md)); Phases 2–4 pending · Target: `pupontech/cotabby-windows` (.NET 9 / WPF, `net9.0` Core) · Source: `pupontech/retype` @ `5f7fb01` (MIT).

## 1. Goal

Make Cotabby the single Windows app for **local autocomplete + neural typo correction + automatic English↔Hebrew keyboard-layout switching**, with one keyboard hook, one tray, one settings UI, one installer, and no Python runtime shipped in Cotabby.

Retype provides three tiny local models (~2.7 MB total) and a large rule/detector layer. Cotabby already provides the hook, focus/UIA pipeline, overlay, insertion machinery, SymSpell dictionaries, settings, and packaging. The work is to port retype's platform-neutral engine into `Cotabby.Core` and wire its two new actions — neural typo fixes and layout switching — through Cotabby's existing single-owner input pipeline.

Out of scope for the first delivery: macOS/Linux Cotabby clients, other target layouts besides `us`/`il`, cloud calls, and replacing Cotabby's GGUF completion engine.

## 2. What we are porting

| Retype component | Python source | Params / size | C# destination |
|---|---|---|---|
| Character GRU LM (en, he) | `neural_lm.py`, `models/char_lm_{en,he}.npz` | 48 emb / 128 hidden / 125 chars, ~90k params, 330 KB each | `Correction/Models/CharacterGruModel.cs` |
| Typo MLP gate (en, he) | `typo_model.py`, `models/typo_mlp_{en,he}.npz` | 32→64→32→1, ~4.3k params, 17 KB each | `Correction/Models/TypoMlpModel.cs` |
| Context GRU LM (en, he) | `context_lm.py`, `models/ctx_lm_{en,he}.npz` | BPE 4096, 2-layer GRU (128/256), ~980k params, ~980 KB each | `Correction/Models/ContextGruLanguageModel.cs` |
| Pure-Python BPE | `context_lm.py` `PurePythonBPE` | 4096 vocab / ~4k merges | `Correction/Models/BpeTokenizer.cs` |
| wordfreq priors | Python `wordfreq` data | en+he packs | precomputed frequency resources |
| Keyboard alignment + candidates | `keyboard_align.py` (603 lines) | — | `Correction/Engine/KeyboardAligner.cs`, `SkipBigramIndex.cs` |
| Noise-channel typo engine | `typo_model.py` (453 lines) | — | `Correction/Engine/TypoEngine.cs` |
| Layout/typo detector | `detector.py` (14.5k lines) | — | `Correction/Engine/` split, ported in phases |
| Keystroke/session logic | parts of `daemon.py` | — | `Correction/Session/CorrectionInputTracker.cs` |
| Windows layout switching | `platform_win.py` `WindowsLayoutManager` | — | `Cotabby.Win32/Input/WindowsKeyboardLayoutService.cs` |

Not ported: the GTK UI, D-Bus tray, the Python daemon lifecycle, IBus/evdev input capture, and the reporting worker.

## 3. Key decisions

### D1 — Pure C# inference, no ONNX Runtime, no Python sidecar

Keep `Cotabby.Core` platform-neutral and dependency-light (currently only `Microsoft.Extensions.Logging.Abstractions`).

- Model math is tiny: one GRU step for `CharGRU` is ~68k MACs; a 10-token `ContextGRU` pass is ~4.4M MACs; the MLP is ~2k MACs.
- Implement an internal `LinearAlgebra` helper (float arrays, transposed weight matrices, loop + `System.Numerics.Vector<float>` or `TensorPrimitives` if we accept a small package) and port the exact forward equations from `neural_lm.py`, `typo_model.py`, `context_lm.py`.
- **Why not ONNX Runtime:** avoids a new native runtime (~15–30 MB, per-RID binaries, version drift) for models whose inference is a few hundred lines of C#; gives exact control over int8 dequantization and parity; keeps the folder-based self-contained publish layout simple.
- **Why not a Python sidecar:** no second runtime/process, no IPC, no installer bloat; avoids duplicate keyboard hooks.
- ONNX export from the PyTorch training code remains a fallback if a future model grows beyond what pure C# can run in budget.

**Parity is a hard requirement.** Python remains the reference implementation; C# additions ship with golden-vector tests generated from retype (see §7).

### D2 — Build-time resource conversion; no wordfreq port

Add a dev-only Python tool `tools/retype-export/` (not shipped) that takes pinned retype `models/*.npz` + `wordfreq` data and writes compact, versioned resources under `src/Cotabby.Core/Resources/Correction/`:

```
Resources/Correction/
  manifest.json        # schemaVersion, retype commit, per-file SHA-256, model/source version
  NOTICE.md            # retype MIT notice, wordfreq data attribution
  en/
    char_lm.cbin       # vocab + float32 weights, little-endian
    ctx_lm.cbin        # vocab/merges + weights (int8 + scales kept, dequantized on load)
    typo_mlp.cbin      # w/b + feat_mean/std + threshold
    wordfreq.cbin.gz   # word -> Zipf score (exact values used by retype)
  he/
    ... same
```

- A tiny `CBinReader` (`magic`, version, section table) reads these; shapes/dtypes are explicit, not inferred.
- `wordfreq` is **never** parsed from Python msgpack at runtime. The exporter snapshots the exact word→Zipf map retype uses (top-N candidate words plus scoring entries) into a compact sorted binary file, gzipped. This also makes the model reproducible and removes a large Python dependency.
- Resources are copied to output like `Resources/Spelling` (`Content Include="Resources\Correction\**" CopyToOutputDirectory="PreserveNewest"`), so the existing folder-based release ZIP carries them.
- `manifest.json` carries source commit + checksums; a Core test asserts resources exist and match checksums. Regeneration is a documented command, not a build step (CI does not need Python).

### D3 — One input owner: Cotabby's `KeyboardHook` / `SuggestionCoordinator`

Never run retype's hook beside Cotabby's hook. Retype's engine becomes a passive advisor inside Cotabby's existing pipeline:

- `KeyboardHook` stays the only global hook.
- `SuggestionCoordinator` stays the only component that mutates the focused field (`ITextInserter` + `IKeyHold`) and talks to the overlay.
- `CorrectionInputTracker` only observes key events and builds the physical-key word buffer; it never suppresses or injects keys.
- The new correction advisor is consulted where Cotabby already runs its typo gate (`SuggestionCoordinator.HandleTypoAsync`, generalized to `HandleCorrectionAsync`).
- Layout switches are performed by a Win32 service (`IKeyboardLayoutService`) called from the coordinator after its usual guards pass.

This preserves Cotabby's ordering invariants: `_keySequence` staleness checks, serialized edit chain (`Chain`), `BeginHold` for accepted keys, `RequiresTextChange` publish waits, and the single credential/secure-field policy flag (`IsCredentialField`).

### D4 — Word-boundary corrections first, mid-word later

Retype's hardest behavior is live mid-word switching (before Space) with evdev/uinput pass-through. Cotabby's hook is observational plus holds, not a grab-and-replay stream. Phase 3 ships:

- Automatic typo fixes at the word-commit point (Space/punctuation/Enter), matching existing Cotabby typo timing.
- Automatic **word-boundary** layout correction: when a completed word is actually the other layout's word (`akuo ` → `שלום `, `יקךךם ` → `hello `), replace the word+delimiter via Unicode insertion and switch the OS layout to the target. Next keys naturally type in the target layout.

Mid-word/live switching, idle-pause fixes, and multi-word back-correction are a later phase using keystroke-prefix tracking and (if needed) `IKeyHold` to keep edits ordered. Designing the boundaries now avoids rewriting the coordinator later.

### D5 — One authority per language

For English and Hebrew words, the retype-derived engine is the authority when enabled; for other languages Cotabby's existing SymSpell `TypoCorrectionAdvisor` remains unchanged. This prevents two correction engines from disagreeing about the same word. The SymSpell dictionaries stay for completion prefix candidates and for de/es/fr/it/ru. A setting can fall back to dictionary-only corrections if models are missing or disabled.

## 4. Target architecture

```
Cotabby.Win32                       Cotabby.Core (platform-neutral)                      Cotabby.App
┌─────────────────────────┐        ┌──────────────────────────────────────────────┐     ┌──────────────────────┐
│ KeyboardHook            │ KeyEvent│ Input/KeyboardEvent (+ScanCode,+Ticks)       │     │ AppHost composition  │
│  WH_KEYBOARD_LL thread  ├───────►│ Input/CorrectionInputTracker (queue + word   │     │  wires services      │
│  KeyHold/HookRouter     │        │   buffer + completed-word chain + timing)    │     │  settings snapshots  │
└───────────┬─────────────┘        │                                              │     └──────────┬───────────┘
            │                       │ Correction/CorrectionAdvisor                 │                │
            │                       │   ├─ Retype WordDecisionEngine (en/he)       │                │
            │                       │   │    ├─ TypoEngine (aligner, skip-bigram,  │                │
            │                       │   │    │   TypoMLP, CharGRU, features)       │                │
            │                       │   │    ├─ LayoutSwitchEngine (CharGRU+zipf)  │                │
            │                       │   │    └─ Context resolver (ContextGRU)      │                │
            │                       │   └─ SymSpell TypoCorrectionAdvisor (others)│                │
            │                       └──────────────────────────────────────────────┘                │
            │                                 │ CorrectionAdvice (Keep / Offer / AutoFix / Switch)      │
            │                       ┌─────────▼──────────────┐        ┌────────────────────────────┐  │
            │                       │ SuggestionCoordinator  │        │ Overlay / Tray / Settings  │  │
            │                       │ HandleCorrectionAsync  │◄──────►│ correction card, counts    │  │
            │                       │ ApplyCorrectionAsync   │        └────────────────────────────┘  │
            │                       └────┬──────────┬────────┘                                        │
            │                            │          │                                                 │
┌───────────▼─────────────┐              │   ┌──────▼──────────────────────┐                          │
│ SendInputTextInserter   │◄─────────────┘   │ IKeyboardLayoutService      │                          │
│ ReplaceAsync (Unicode)  │                  │ Win32: GetKeyboardLayout*,  │                          │
└─────────────────────────┘                  │ WM_INPUTLANGCHANGEREQUEST   │                          │
                                             └─────────────────────────────┘                          │
```

## 5. Component design

### 5.1 Hook event enrichment (`Cotabby.Core/Input`, `Cotabby.Win32/Input`)

`KeyboardEvent` gains optional init fields (defaults keep existing tests/callers compiling):

```csharp
public int ScanCode { get; init; }
public bool IsExtended { get; init; }
public long TimestampTicks { get; init; } // Stopwatch.GetTimestamp() at hook callback
```

`KeyboardHook.HookCallback` already holds `RawKey((vk, scanCode, isUp, extended))` and `KBDLLHOOKSTRUCT`; stamp each raised event. Keep `OnKeyEvent` paths fast; only cheap field copies added on the hook thread. Key-up events already reach subscribers (`IsKeyDown == false`), which the tracker uses for hold/rollover timing.

### 5.2 Physical key/layout model (`Core/Correction/Data`)

- `PhysicalKeymap`: per-layout table mapping Windows scan code (set 1; extended flag where relevant) + Shift → character, for `us` and `il`. Derived from retype's `keycodes.py` `LAYOUTS` mapped from PC/AT scan codes; verified against Windows US and standard Hebrew layouts on a real machine. Both layouts share the same physical key positions.
- `LayoutCodes`: `"us"` for primary-language HKL `0x09` (en-US/en-GB etc.), `"il"` for `0x0D` (he-IL). Unknown HKLs are ignored (no switching).
- `IKeyboardLayoutService` (Core/Input):
  ```csharp
  public interface IKeyboardLayoutService
  {
      IReadOnlyList<string> InstalledLayouts { get; }       // e.g. ["us","il"]
      string? CurrentLayout { get; }                        // reads foreground thread HKL
      bool SwitchTo(string layout, TimeSpan timeout, CancellationToken ct);
  }
  ```
- Win32 implementation `WindowsKeyboardLayoutService` (`Cotabby.Win32/Input`):
  - Enumerate with `GetKeyboardLayoutList`; current with `GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _))`.
  - Switch with `PostMessageW(hwnd, WM_INPUTLANGCHANGEREQUEST, 0, targetHkl)` then poll until active layout matches, with timeout and settle (same technique as retype `platform_win.py`). Verify `ForegroundTarget.Holds(field)` before and after.
  - Add the three interop declarations to `NativeMethods.cs`.
  - Pure mapping logic (`Hkl` primary language ID → code) lives in Core, unit-tested; P/Invoke wrapper lives in Win32.
- If Hebrew (`il`) is not installed, layout switching reports unavailable; settings shows a hint (“Add Hebrew in Windows Settings → Time & language → Language & region”) and only typo correction runs.

### 5.3 Correction input tracker (`Core/Correction/Session`)

`CorrectionInputTracker` is a pure state machine fed by `KeyboardEvent`s; no model calls, no OS calls.

Responsibilities:
- Maintain current word's `KeySample` list: virtual key, scan code, extended, modifiers, character, timestamp ticks, key-down/up pairing, repeat flag, layout at key time.
- Maintain `CompletedWord` chain (last 5 words: keys + layout + rendered text + trigger) for context/back-correction decisions.
- Handle word boundaries (Space, punctuation, Enter), Backspace/Delete (pop/poison buffer), shortcuts/navigation (reset), layout change (reset), oversize words (reset), IME mode keys (reset).
- Expose immutable snapshots to the advisor and clear/notify methods:
  ```csharp
  void Observe(KeyboardEvent ev, string activeLayout);
  void NoteHostEdit(int deletedUtf16Count, string insertedText, string? newLayout); // after accept/auto-fix
  void Reset(); // focus change, pause, settings change, secure field
  CorrectionKeySnapshot CurrentWord { get; }
  ```
- Subscription/ordering in `AppHost`: after inline features (Emoji/Macro) and before/alongside `SuggestionCoordinator`; ignore events where `args.Suppress` is already true (inline capture consumed them). It does not set `Suppress`.
- Privacy/gating: tracker is cleared and skips recording when settings disabled/paused, current field is credential/secure, IME composing, or app excluded. It must never log typed text; counts only.
- The coordinator calls `NoteHostEdit` after accepts, automatic fixes, manual paste? (paste key resets via shortcut), and focus changes. On coordinator-applied edits, keys sent by `SendInputTextInserter` are marked `InputMark.Input` and never raised to handlers, so the tracker stays clean.

### 5.4 Model runtime (`Core/Correction/Models`)

Each class mirrors the Python math exactly (float32 arrays, same gate order, same clipping):

- `CharacterGruModel` — `MeanLogProb(string)`, `PrefixMeanLogProb(string)`, bounded caches (`ConcurrentDictionary` with size cap or simple LRU). Transposed weights (`w_ih_t`, `w_hh_t`, `head_w_t`) precomputed at load.
- `TypoMlpModel` — `Score(ReadOnlySpan<float> features)`, `Threshold`; uses same GELU/sigmoid as `typo_model.py`.
- `BpeTokenizer` + `ContextGruLanguageModel` — port `PurePythonBPE` (exact vocabulary/merge ranks and pre-tokenization) and `ContextGRULM` scoring (`score_candidates`, context log-prob APIs used by `ContextTypoResolver`). Weights: keep int8 + row scales; dequantize once at load.
- `CorrectionModelSet` — lazy per-language loader (`en`, `he`), `IsReady(layout)`, background initialization (Task) matching the cold-dictionary pattern in `SymSpellCorrector`; returns “unavailable” until ready so the first keystrokes are never blocked.
- `LinearAlgebra` — small internal helpers with deterministic accumulation; parity tolerance tuned before flipping defaults.

### 5.5 Ported engines (`Core/Correction/Engine`)

Mirror retype modules one-to-one so parity is mechanically testable:

1. **`KeyboardAligner`** — port `keyboard_align.py` (`AlignResult`, weighted physical alignment, skip-bigram candidate retrieval helpers).
2. **`FrequencyLexicon` + `SkipBigramIndex`** — load exported word→Zipf map; build length-bucketed skip-bigram index lazily per language (same candidate window as retype).
3. **`TypoFeatureExtractor` + `TypoEngine`** — port `extract_features` (32 features), `NoisyChannelTypoEngine`, `NeuralTypoScorer`, and the gating rules from `suggest_minor_typo` (swap/omit/repeat/rollover). Include the user-irrelevant restrictions (code, URLs, all-caps, single-letter, short words) exactly.
4. **`LayoutSwitchEngine`** — port whole-word `LanguageDetector.detect` path: score candidates in both layouts using CharGRU + Zipf + margins, safety gates (`_strip_outer_punct`, script validity, domain/path guards, code guards, known-word guards, min length, confidence margin), return `SwitchDecision`.
5. **`WordDecisionEngine`** — facade returning immutable decisions:
   ```csharp
   public abstract record WordDecision
   {
       public sealed record Keep : WordDecision;
       public sealed record TypoFix(string Layout, string FromText, string ToText,
           string Kind, string Reason, double Zipf, IReadOnlyList<KeySample> Keys) : WordDecision;
       public sealed record SwitchLayout(string FromLayout, string ToLayout,
           string FromText, string ToText, string Reason, double Margin, double ToZipf) : WordDecision;
       public sealed record BackCorrect(...) : WordDecision;
   }
   ```
6. **Optional later layers** (behind internal feature flags until ported and tested): context resolver (`ContextGRU` + `ContextTypoResolver`), missing-space/space-shift/pre-typo suggestions, multi-word back-correction, prefix/mid-word detection. Each is a separate engine class with its own fixture suite.

**Porting strategy for the 14.5k-line detector:** do not hand-transpile the whole file. Build the Python fixture exporter first (`tools/retype-export/export_fixtures.py`), extract every pure function and threshold from retype as needed per milestone, and keep each engine's public surface at the decision level. The Python repo remains the training/reference source.

### 5.6 Advisor and coordinator integration (`Core/Correction`, `Core/Suggestions`)

- Introduce `ICorrectionAdvisor` / `CorrectionAdvisor` in Core, composed of:
  - `RetypeCorrectionEngine` (en/he), and
  - existing `TypoCorrectionAdvisor` (SymSpell) as fallback for other languages.
- Generalize the advice shape (replacing/extending `TypoAdvice`) so a decision can be a typo offer, auto-fix, layout-switch offer, layout-switch auto-apply, or suppression, plus a `CorrectionKind` for UI labels.
- `SuggestionCoordinator.HandleTypoAsync` becomes `HandleCorrectionAsync`:
  - Runs after the existing availability/paused/secure/credential/IME gates and before completion generation.
  - Reads `CorrectionInputTracker` snapshot for the committed word + history + active layout; matches against `field.PrecedingText`’s trailing committed word (UIA text is source of truth).
  - Calls advisor; decision handling mirrors today’s typo actions:
    - **Offer:** present existing correction overlay card (`OverlayStyle.Correction`) with the corrected text (and a kind label/pill); accept key calls `ApplyCorrectionAsync` with the plan.
    - **Auto-fix:** same guards as today (`_lastAutoFixedText`, `keySequence` unchanged, live field re-read, plan recomputed) → edit.
    - **Proceed / Suppress:** as today.
- `ApplyCorrectionAsync` generalizes to `ApplyCorrectionAsync(CorrectionPlan plan, ...)`:
  1. Re-read focused field; reject if selection or field changed.
  2. Plan replacement against live `PrecedingText`; for layout switch verify target layout is installed/current OS layout matches `fromLayout` (or field text ends with from-layout rendering).
  3. If plan includes `TargetLayout`: call `_layout.SwitchTo(targetLayout, timeout, ct)` (off hook thread). If it fails, abort without editing (or switch back if it partially changed; log).
  4. `_inserter.ReplaceAsync(field, deleteCount, replacementText)` — `VK_PACKET` Unicode insertion is layout-independent, so the visible result is correct regardless of type timing.
  5. Notify tracker (`NoteHostEdit`), overlay clear, `SetPublishBaseline`, `SchedulePrediction(requiresTextChange: true)`.
- **Overlay while auto-applying:** existing correction card style; optional brief confirmation can be added with tray count later without touching the decision path.

### 5.7 Settings, tray, counters, UI (`Cotabby.App`)

- `AppSettings` new fields (missing in older JSON → defaults): e.g.
  ```csharp
  public bool NeuralCorrections { get; set; } = true;        // en/he typo engine
  public bool AutomaticLayoutSwitching { get; set; } = true; // word-boundary en<->he
  public bool OfferLayoutSwitches { get; set; } = true;
  ```
  Snapshot into `SuggestionSettings` as before (immutable per request). `NeuralCorrections` only takes effect when model resources load and the language is en/he.
- `WritingPane`: rows under Corrections for “Neural typos (English & Hebrew)”, “Automatic layout switching (English ↔ Hebrew)”; show installed-layout status from `IKeyboardLayoutService.InstalledLayouts`; keep existing dictionary chips and auto-fix toggle.
- Correction counts: `CorrectionStatsStore` in `%APPDATA%\Cotabby\correction-stats.json` via `AtomicFile` — `{ total, typos, layoutSwitches }`, counts only, no words. Increment only after successful edits/switches. Show total/last-fix in tray tooltip/menu (like retype's live SNI) and in Home/Performance panes; session count in memory. Privacy: corrected words stay in memory only.
- Threading: model loading/index building on background tasks; advisor calls run inside the existing prediction work off the UI/hook thread; hook thread only copies fields/appends samples.

## 6. Repository layout and ownership

```
src/Cotabby.Core/
  Input/IKeyboardLayoutService.cs        (new contract)
  Input/KeyboardEvent.cs                 (add ScanCode/IsExtended/TimestampTicks)
  Correction/
    CorrectionSettings.cs
    CorrectionAdvisor.cs
    Models/ (CBinReader, BpeTokenizer, CharacterGruModel, TypoMlpModel, ContextGruLanguageModel, CorrectionModelSet)
    Data/   (PhysicalKeymap, LayoutCodes, FrequencyLexicon, SkipBigramIndex)
    Engine/ (KeyboardAligner, TypoFeatureExtractor, TypoEngine, LayoutSwitchEngine, WordDecisionEngine, ...)
    Session/(CorrectionInputTracker, WordKeyBuffer, CompletedWordChain)
  Resources/Correction/                  (generated resources + manifest + NOTICE)
  Spelling/TypoCorrectionAdvisor.cs      (kept; composite provider)
  Suggestions/SuggestionCoordinator*.cs  (generalize typo handling + layout-aware apply)
src/Cotabby.Win32/
  Input/WindowsKeyboardLayoutService.cs
  Interop/NativeMethods.cs               (+ HKL/PostMessage interop)
src/Cotabby.App/
  Hosting/AppHost.cs                     (wire tracker, advisor, layout service)
  Settings/AppSettings.cs                (+ ToSuggestionSettings)
  UI/Settings/Panes/WritingPane.cs       (+ correction rows)
  Tray / Home metrics                    (+ live counters)
tools/retype-export/
  export_models.py, export_fixtures.py, README.md
tests/Cotabby.Core.Tests/Correction/
  Models/, Engine/, Session/, Advisor/   (golden vectors + fixtures + unit tests)
```

No new third-party NuGet package is required if `LinearAlgebra` uses `System.Numerics.Vector<float>`/manual loops; `System.Numerics.Tensors` is optional if benchmarks justify it. `Cotabby.Core.csproj` copies `Resources\Correction\**` like `Resources\Spelling\**`.

## 7. Verification strategy

1. **Model golden vectors** (`export_fixtures.py` → JSON): hundreds of inputs per model with Python outputs:
   - `CharacterGruModel`: mean/prefix log-prob for words (English + Hebrew, edge cases).
   - `BpeTokenizer`: token ID sequences for sentences/words.
   - `ContextGruLanguageModel`: candidate scores/log-probs for context sequences.
   - `TypoMLPModel`: feature vector → pre-sigmoid score for real examples.
   - C# tests compare float values within ~1e-4 relative tolerance and assert decisions match exactly.
2. **Aligner/engine fixtures:** word pairs, keyboard layouts, expected alignments/features; port retype's `keyboard_align`/`typo_model` test cases as data.
3. **Decision parity corpus:** generate scenarios from retype's detector tests and synthetic sweeps:
   - English/Hebrew prose words, typos (swap/omit/repeat/rollover), real-word keep cases, names, code/URLs/paths/identifiers, CSV/numeric, short words, all-caps, apostrophes/hyphens, mixed bilingual sentences.
   - For each scenario record expected `Keep`/`TypoFix`/`SwitchLayout` and reason/from/to. C# replays keystrokes through `CorrectionInputTracker` + `WordDecisionEngine` (pure, no hook/Win32).
4. **Zero-false-positive gate:** CI sweeps like retype's AGENTS rules — English OOV dictionary words, low-Zipf words, code/CSV identifiers, words from ES/FR/DE/IT/PT must never be changed. Existing Cotabby tests (`TypoGateTests`, `TypoCorrectionAdvisorTests`, `SuggestionCoordinatorTypoTests`, credential/IME tests) must stay green.
5. **Coordinator tests:** extend `CoordinatorHarness`/`Fakes` with fake `IKeyboardLayoutService` and correction advisor:
   - auto typo fix applies via `ReplaceAsync` with right delete count/text;
   - layout switch action calls `SwitchTo` then replaces word+delimiter and schedules prediction;
   - stale `keySequence` skips edit; layout switch failure applies no edit;
   - secure/paused/excluded/IME fields never record or act; accept overlay flow works; `NoteHostEdit` resets tracker.
6. **Win32 tests (Inference.Tests):** HKL→layout mapping, `ForegroundTarget` interaction, hook callback populates ScanCode/timestamp; manual matrix on Windows: Notepad, Chrome/Edge, Electron app, Word, VS Code, terminal; US+Hebrew installed; Alt+Shift user switching; fast typing; password field; CJK IME.
7. **Benchmarks:** small benchmark test/tool measuring per-word decision latency; targets: CharGRU ≤0.5 ms, typo gate ≤4 ms, context pass ≤5 ms when used, total typical ≤5 ms, model/index warmup deterministic. Cold-start work on background task; no model call on hook thread.

## 8. Delivery phases

| Phase | Scope | Exit criteria |
|---|---|---|
| **0 — Foundations** | Exporter + `CBinReader` + C# model classes + golden-vector tests; extend `KeyboardEvent`; add `IKeyboardLayoutService` + Win32 implementation; benchmark harness | Golden vectors pass; parsed resources load; layout read/switch works on a Windows test machine with US+Hebrew; no behavioral change yet (feature flag off) |
| **1 — Neural typos (en, then he)** | KeyboardAligner, FrequencyLexicon/SkipBigramIndex, TypoFeatureExtractor, TypoEngine, TypoMLP + CharGRU; integrate as provider in `CorrectionAdvisor`/`TypoCorrectionAdvisor`; settings toggle; fixture + zero-FP sweeps | Parity on typo fixtures; en/he typo decisions match retype; existing typo tests green; FP sweeps clean; feature enabled by default for en/he (or behind opt-in until owner validates Windows corpus) |
| **2 — Layout switching (word boundary)** | `CorrectionInputTracker` feeding committed words; LayoutSwitchEngine (whole-word `us`↔`il` + guards); extended `CorrectionAdvice`/coordinator apply with `SwitchTo` + `ReplaceAsync`; overlay card/accept; settings + installed-layout hint; tests | `akuo ` → `שלום ` and `יקךךם ` → `hello ` in supported apps with layout switched; no edits in secure/paused/IME/code/URL cases; coordinator tests green; manual Windows matrix passes |
| **3 — Retype feature parity** | ContextGRU resolver, missing-space/space-shift/pre-typo typo kinds, multi-word back-correction, idle/mid-word switching (with hold/queue policy); broad fixture parity | Each feature has fixtures + zero-FP sweep; mid-word gated by setting until proven; benchmark budgets met |
| **4 — Unified UX & packaging** | Persistent correction counters (total/typo/layout), live tray count/last fix, dashboard/settings stats, docs/release notes, attribution notice in release ZIP | Counts persist without storing words; tray/settings reflect live; release build carries resources + NOTICE; full CI green |

## 9. Risks and mitigations

| Risk | Mitigation |
|---|---|
| 14.5k-line detector port drifts from retype / false positives | Fixture-driven port; one engine class per retype module; keep Python as oracle; zero-FP sweeps in CI; conservative defaults (wrong fix worse than missed fix) |
| Windows physical keymap differs from Linux `keycodes.py` | Map by Windows scan code; test against real US/IL layouts; fallback to character-based path only for typo engine (alignment needs scan codes); log unknowns, never guess |
| Windows layout switching blocked/fails (HKL missing, elevated window, policy) | Enumerate HKLs; check foreground ownership; timeout + verify current layout; abort edit if switch fails; user hint when Hebrew not installed |
| Race with completions/accepts/double-tap/holds | Coordinator remains single owner; tracker resets on accept/edit/focus; `_keySequence` guards; reuse `Chain`/`RequireTextChange`; no parallel hook |
| Numeric mismatch from SIMD/FMA/float order | Golden-vector tolerance tests; keep decision margins from retype; if near-threshold drift appears, use scalar reference path for decision-critical scoring |
| Cold start / memory of indices/models | Background initialization per language like `SymSpellCorrector`; lazily load only enabled layouts; measure memory (target < ~40 MB for en+he); skip decisions until ready |
| Licensing / provenance | Preserve MIT notice for retype-derived code/models, wordfreq attribution in `Resources/Correction/NOTICE.md` and release ZIP; manifest pins source commit/hashes; verify wordfreq data terms before shipping |
| Credential/secure fields or sensitive text exposure | Reuse `IsCredentialField` single policy; tracker clears and ignores secure/paused fields; no typed/recent word logging or persistence; only numeric counters on disk |
| Hook callback slowdown (300 ms Windows timeout) | Tracker handler only copies primitives into queue; zero model/OS/UI work on hook thread; keep existing watchdog; benchmarks/instrumentation |

## 10. Open decisions for the owner

1. Default-on vs opt-in for Phase 1 neural typos (conservative rollout: opt-in for one release, then default-on after Windows corpus validation).
2. Whether automatic layout switching should be default-on (retype-like) or opt-in initially; and whether terminals/code editors are excluded by default.
3. Whether to keep the existing SymSpell typo gate as fallback for en/he when the neural models fail to load (recommended: yes), or skip corrections entirely.
4. Whether to also surface correction count/last fix in the tray in Phase 2 or wait for Phase 4 UX milestone (implementation is small once stats exist).
