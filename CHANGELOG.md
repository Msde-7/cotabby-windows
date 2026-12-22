# Changelog

## 0.9.0 (2026-12-22)

Replaces the hand-ported C# retype engine with the vendored offline Rust engine
from `uriva/retype` v0.3.4 and syncs the FuJacob/cotabby Dec 2026 upstream fixes.

### Added

- **Rust retype engine v0.3.4:** the vendored offline engine from
  `uriva/retype` v0.3.4 ships as `cotabby_retype.dll` (MIT, no network or
  telemetry modules) and is called from C# through P/Invoke. It supports
  sub-millisecond English and Hebrew neural typo correction, missing-space
  splits, space-shift merges, real-word contextual and lookahead fixes, and
  optional automatic English/Hebrew keyboard layout switching.
- **Upstream `FuJacob/cotabby` December 2026 fixes:**
  - `#981`: low-power auto-pause defaults off.
  - `#867`: ghost rows stay above the field bottom.
  - `#919`: accept only painted ghost text; a swallowed post-exhaustion Tab never accepts unseen text.
  - `#923`: re-check focus before synthetic edits.
  - `#921`: DPAPI-stored approved endpoint server origin.
  - `#929`: ephemeral endpoint client, same-origin redirect guard, and bounded SSE streams.
  - `#930`: expanded secret scrubbing, password-manager exclusions, and bounded Cotypist import.
  - `#917`: pinned Hugging Face commit URLs and fail-closed SHA-256 checksum verification for all built-in models.

### Fixed

- Typo fixes come only from the retype engine and its list of 99 common misspellings
  (`recieve`, `definately`). The dictionary corrector removed in 0.8.6 no longer runs behind
  them, so names, brands, technical terms and text in other languages stay as typed.
- Turning **Writing Completions** off again unloads the local model, stops screen reading and
  asks for no suggestions in the background.
- The tray menu switches for **Typo correction** and **Writing completions** are back. With
  completions off, the menu hides their options and Settings greys them out.
- A fix that spans two words (`where ware you`) can be accepted with the accept key.
- The keyboard layout switches only once the wrong-layout word was replaced.
- `tbh`, `sdk` and `otp` are no longer rewritten.
- Hebrew is again among the default dictionaries that check suggested words.

### Changed

- Kept a single Windows keyboard hook, atomic `SendInput` batch replacement with
  key holding during fast typing, and Cotabby's `IsCredentialField` gate before
  reading field text.
- Retained Settings tab scroll reset, dimmed disabled Settings rows, and the
  chat-completions system-message instruction.
- Windows CI and release workflows build and test the Rust engine with
  `cargo test --release` and `cargo build --release`, and the release verification
  confirms `runtimes/win-x64/native/cotabby_retype.dll` and
  `Resources/RetypeModels/char_lm_en.npz` exist before zipping.

## 0.8.9 — 2026-12-21

### Fixed

- Automatic typo correction now checks the word as soon as the app shows the space.
  The next letter used to cancel a fix while Cotabby waited to request a completion.
- Keys typed during a correction now arrive after the replacement, in order.
- A skipped or rejected replacement no longer prevents a later attempt on the same word.
- Cotabby checks that the original field still has focus before sending each batch
  of keys. It checks sign-in and verification metadata before reading field text.
  This adapts the focus check from [Cotabby #923](https://github.com/FuJacob/cotabby/pull/923).

Regression tests cover fast typing, keys arriving during a replacement, and focus changes.
The bundled models, memory requirements, and self-contained Windows x64 ZIP layout are unchanged.

## 0.8.8 — 2026-12-21

The release workflow stopped during testing. Version 0.8.9 includes these changes.

## 0.8.7 — 2026-12-21

### Fixed

- Ordinary English and Hebrew typos are corrected again. The retype-derived engine now runs
  retype's deterministic stages before the neural abstention gate: the curated English
  misspelling table (`definately` → `definitely`, `recieve` → `receive`, `becuase` → `because`,
  `tomorow` → `tomorrow`), single-character repetition (`helllo` → `hello`), adjacent
  transposition (`wrold` → `world`, `teh` → `the`, `adn` → `and`, `thsi` → `this`) and
  single-character omission, with retype's Zipf, competitor-gap and character-LM thresholds.
  Previously only the neural gate ran, and it keeps almost every common typo, so corrections
  rarely fired and only completions appeared.
- A typo replacement is now sent as one `SendInput` batch with its deletes, so losing the
  foreground mid-edit can no longer leave the word half deleted.

## 0.8.6 — 2026-12-21

### Changed

- Made the built-in English and Hebrew neural typo engine the only typo-correction path in
  `CorrectionAdvisor`. Removed SymSpell/dictionary fallback from typo correction (including while
  models are loading, unavailable, or for other languages) and removed the `NeuralCorrections`
  toggle and `Spelling dictionaries` picker from **Settings → Writing** and the system tray menu.
  Existing `settings.json` keys still deserialize cleanly without error.
- Renamed **1. Typo correction** to **1. Neural typo correction** and simplified the status text
  to `Neural typo correction only`.

## 0.8.5 — 2026-12-21

### Changed

- Reorganized **Settings → Writing** into exact execution order with a live status summary line
  at the top: **1. Typo correction** (runs first on finished words; `Typo correction`,
  `Neural typo models`, `Offer corrections`, `Auto-fix after Space`, and `Spelling dictionaries`)
  and **2. Full autocomplete** (runs after typo correction passes; off unloads the local model
  and dims `Length`, `Acceptance`, `Profile`, and `Context`).
- Matched the system tray menu labels and order (`Typo correction`, `Neural typo models`,
  `Full autocomplete`) and simplified the status text (`Typo correction only · Neural models`,
  `Typo correction only · Dictionaries`, `Autocomplete and typo correction are off`).
- Rewrote descriptions in plain language, removing "calibrated abstention gate" jargon.

### Fixed

- Wired `Rows.Toggle` to `Checked`/`Unchecked` (under `SettingsContext`'s refresh guard) so UI
  Automation `TogglePattern.Toggle()` saves settings and updates row dimming like a mouse click.

### Included since 0.8.4

- Send chat-completions instruction as system message to prevent prompt echoes (`a7ec18c`).

## 0.8.4 — 2026-12-21

### Fixed

- Visually dim disabled Settings rows (`Opacity = 0.45`, matching planned rows) so turning off
  **Writing Completions**, **Typo Corrections**, or **Offer Corrections on Typo** clearly greys
  out the dependent rows and switches.

## 0.8.3 — 2026-12-21

### Fixed

- Reset each Settings pane's scroll position to the top when switching panes via the sidebar (and
  reset search results scroll when typing a new query), so **Settings → Writing** always opens
  showing the top-level **Features** card instead of staying scrolled down to **Context**.
  Search-result jumps still scroll to the matched row.

## 0.8.2 — 2026-12-21

### Changed

- Moved all writing and typo correction on/off switches into a top-level **Features** card at the
  top of **Settings → Writing** (**Writing Completions**, **Typo Corrections**, **Offer Corrections
  on Typo**, **Automatically Fix Typos**, and **Neural Typo Corrections**), with **Spelling
  Dictionaries** directly below.

## 0.8.1 — 2026-12-21

Adds a **Writing Completions** toggle so Cotabby can run in typo-correction-only mode using the
bundled offline English and Hebrew neural typo models without loading the completion model or
generating ghost-text suggestions.

### Added

- `CompletionsEnabled` setting (default `true` for backward compatibility) in `SuggestionSettings`
  and `AppSettings`, exposed as **Enable Writing Completions** at the top of **Settings → Writing**
  and as a checkable **Writing Completions** item in the system tray menu.
- When completions are turned off:
  - English and Hebrew automatic/offered neural typo corrections stay active (behind the existing
    credential-field gate).
  - Ghost-text generation, anchor restores, prompt prewarming, post-correction/post-accept
    prefetching, endpoint prewarming, and screen OCR are skipped.
  - The local completion model is unloaded to free memory and is not loaded on startup until
    completions are turned back on.
  - Post-correction `Tab` ownership is skipped so the next `Tab` passes through to the host.
  - Status text reports `Ready · Neural typo corrections only` (or `Ready · Typo corrections only`
    when neural corrections are off), completion-only rows in **Settings → Writing** are disabled,
    and completion-only tray menu items are hidden.
- Unit tests in `SuggestionCoordinatorNeuralCorrectionTests` and `SettingsStoreTests`.

### Included since 0.8.0

- Batched short Windows typo corrections in one `SendInput` call (`676e976`).
- Automatic English and Hebrew typo fixes enabled by default before completion (`ba354fd`).

## 0.8.0 — 2026-12-21

This adds Phase 0 and Phase 1 of the retype neural correction architecture. The CharGRU,
TypoMLP, ContextGRU/BPE, keyboard aligner, skip-bigram index, and noisy-channel typo engine
are now ported to C# and connected to Cotabby's existing correction advisor and coordinator.

### Added

- Dev-only export pipeline in `tools/retype-export/`. It converts pinned retype `.npz` models
  and wordfreq data into versioned `.cbin` files under
  `src/Cotabby.Core/Resources/Correction/`, with `manifest.json` (commit, sizes, SHA-256) and
  `NOTICE.md` (retype MIT notice and wordfreq attribution). It also produces the golden-vector
  and decision fixtures.
- C# correction runtime in `Cotabby.Core/Correction/`: `CBinReader`, `CharacterGruModel`,
  `TypoMlpModel`, `BpeTokenizer`, lazy `ContextGruLanguageModel`, `CorrectionModelSet`,
  `KeyboardAligner`, `FrequencyLexicon`, `SkipBigramIndex`, `TypoFeatureExtractor`,
  `TypoEngine`, `WordDecision`, and `WordDecisionEngine`.
- Composite correction advisor through `ICorrectionAdvisor` and `CorrectionAdvisor`. Retype is
  the single authority for English and Hebrew once its engine is ready. SymSpell still handles
  other languages and acts as the fallback when neural corrections are off, still loading, or
  failed to load.
- Settings entries: a "Neural Typo Corrections" toggle in Writing, on by default, and the
  correction settings snapshot on `SuggestionSettings`.
- Input and layout groundwork: `KeyboardEvent` now has `ScanCode`, `IsExtended`, and
  `TimestampTicks`, filled by `KeyboardHook`; `IKeyboardLayoutService`, `LayoutCodes`,
  `PhysicalKeymap` for US and IL, and `WindowsKeyboardLayoutService` for HKL enumeration and
  `WM_INPUTLANGCHANGEREQUEST` switching.
- Tests for golden-vector parity on every model, aligner, skip-bigram, and typo-engine parity,
  the decision corpus, zero-FP sweeps over 1,362 words, advisor and coordinator integration,
  layout and keyboard events, and the `tools/Cotabby.Tools.CorrectionBench` benchmark. Latency
  budgets pass on Linux: CharGRU 0.41 to 0.52 ms against a 0.5 ms budget, typo gate 2.1 to
  2.7 ms against 4 ms, and the ContextGRU pass about 3.1 to 3.4 ms against 5 ms.

### Notes

- Phase 2 (word-boundary layout switching tracker, engine, and coordinator apply), Phase 3
  (context and extended typo kinds), and Phase 4 (stats, tray, and packaging UX) are not in
  this change. See `docs/retype-neural-correction-phase-0-1.md`.
- Core tests on Linux passed 2,508 of 2,512. The 4 failures are pre-existing locale-dependent
  macro tests that also fail on the untouched baseline.
- Memory after loading both languages is about 103 MB managed heap, above the 40 MB target in
  the architecture. Shrinking it is a follow-up.
- The local release ZIP includes the correction resources, `NOTICE.md`, third-party notices,
  and the license, and its extraction check verifies them. The release workflow still needs
  the matching required-file update; the current GitHub token lacks `workflow` scope.

## 0.7.1 — 2026-12-13

Adds four ultra-small, pure-Transformer base models for fast local autocomplete
with full KV-cache prefix reuse on CPUs and integrated GPUs.

### Added

- **Granite 4.0 350M** (`granite-4.0-350m`, `ibm-granite/granite-4.0-350m-base-GGUF`,
  `granite-4.0-350m-base-Q6_K.gguf`, 279 MB, 4096 ctx).
- **Qwen 2.5 0.5B** (`qwen-2.5-0.5b`, `mradermacher/Qwen2.5-0.5B-GGUF`,
  `Qwen2.5-0.5B.Q4_K_M.gguf`, 379 MB, 4096 ctx).
- **SmolLM2 360M** (`smollm2-360m`, `mradermacher/SmolLM2-360M-GGUF`,
  `SmolLM2-360M.Q6_K.gguf`, 350 MB, 4096 ctx).
- **SmolLM2 135M** (`smollm2-135m`, `mradermacher/SmolLM2-135M-GGUF`,
  `SmolLM2-135M.Q8_0.gguf`, 138 MB, 4096 ctx).
- Catalog metadata unit test verifying unique IDs, file names, Hugging Face
  URLs, verified sizes, and context lengths.

### Verification

- `Cotabby.Core.Tests`: 2,474 passed, 0 failed.
- `Cotabby.Inference.Tests`: 402 passed, 0 failed, 4 skipped.
- `Cotabby.App` Release build: 0 warnings, 0 errors; verified HTTP 200 and exact
  `Content-Length` on all four Hugging Face URLs.

## 0.7.0 — 2026-12-13

Upstream sync with `Msde-7/cotabby-windows` (`ddce823`) plus the warm Pith-style
Settings restyle (`feat/warm-settings-theme`) and a Win32 keyboard-hook fix.

### Added

- **Upstream `Msde-7/cotabby-windows` sync (133 commits):** code-built Settings
  with search, status-first Home page, Pause controls (15 min / 1 hour / until
  tomorrow), shortcut recorder, per-app shortcuts, inline emoji & macros,
  automatic typo corrections, typing history (opt-in), screen/app/clipboard
  context, live CPU/Memory/GPU performance graphs, hybrid model prompt
  checkpoints, custom GGUF support, and optional OpenAI-compatible endpoint
  support (defaults to Local model).
- **Warm sidebar Settings restyle:** cream (light) and warm charcoal (dark)
  palette with orange `#DD6528` accent, serif page titles, hairline row
  dividers, Windows 11 caption tinting, slim themed dark-mode vertical
  scrollbar, and greyed "Not yet in Cotabby" placeholders for planned features.

### Fixed

- Added missing `EntryPoint = "PostThreadMessageW"` on `NativeMethods.PostThreadMessage`
  in `Cotabby.Win32`, fixing `EntryPointNotFoundException` in the keyboard hook
  watchdog when reinstalling a dropped hook and preventing shutdown timeouts.

### Verification

- `Cotabby.Core.Tests`: 2,474 passed, 0 failed.
- `Cotabby.Inference.Tests`: 401 passed, 0 failed, 4 skipped.
- `Cotabby.App` Release build: 0 warnings, 0 errors; folder-based self-contained
  `win-x64` ZIP verified with full `runtimes\win-x64` native layout.

## 0.6.0 — 2026-10-17

TabType Phase 1 (from this fork's own `openspec/audit/` plan), ported onto the
Windows architecture. [Scope and limits](docs/tabtype-phase1.md).

### Added

- **Bounded, sanitized diagnostics.** `C:\tmp\cotabby-live.log` rotates at
  8 MiB and keeps three backups; every file, console and debugger line is
  passed through the secret sanitizer; verbosity (Information / Debug /
  Warning / Error) is a live setting in Advanced. Rotation, an unwritable
  path and oversized records all fail soft.
- **Extra field protection** (opt-in, Settings → Apps): exact
  password-manager process defaults (1Password, KeePass, KeePassXC,
  Bitwarden, Enpass, Dashlane), a transient mixed-character pause in plain
  single-line fields, and four more credential labels.
- **Battery-aware inference** (opt-in, Settings → Advanced): throttles
  debounce and completion budget on battery, defers new requests below the
  configurable threshold with hysteresis, and resolves to normal behavior for
  AC, charging, desktops and unreadable power state.
- **Suggestion statistics** (opt-in, Settings → Performance): in-memory,
  count-only funnel with refresh and clear. No text, identifiers, timestamps,
  files or telemetry.

### Fixed

- `SYSTEM_POWER_STATUS` was declared 16 bytes with the energy-saver byte after
  `BatteryFullLifeTime`, so it was read at offset 12 instead of 3 and the
  Low Power Mode pause could never engage. The struct now matches the real
  12-byte layout and a test pins the size and offset.
- The Windows verification workflow now runs `tests/Cotabby.Win32.Tests`, so
  the field-identity regressions execute; previously that project was built
  but never tested.
- Two synthetic secret fixtures were repaired after their values lost their
  provider shape, which had been failing the sanitizer suite.

### Scope and verification

- 418 Core tests pass; Windows-targeted App and regression-tool builds are
  clean. The real Settings window is exercised on Windows CI for every new
  control.
- Nothing from upstream that was previously declined is imported here: no
  typing history, no cloud endpoint, no clipboard context, no telemetry.
- Owner live validation still pending: physical keys, real model output, a
  real battery/energy-saver transition, and browser credential-metadata
  recall. The entropy pause can also delay suggestions over code.

## 0.5.1 — 2026-10-16

### Fixed

- Selectively port model-download hardening from Windows upstream
  [Msde-7/cotabby-windows e625947](https://github.com/Msde-7/cotabby-windows/commit/e625947):
  restart rather than append when a server ignores HTTP Range; reject truncated
  responses and non-GGUF downloads; replace invalid existing final files.
- Validate 206 Content-Range offsets and total length before resuming. Promote a
  416 partial only when the server's explicit total equals the local file size.
- Remove download error-body and redirected-URL logging.

### Scope and verification

- 14 deterministic downloader cases supplement the existing 319 tests. Hosted
  Windows workflows also build, publish and exercise existing synthetic runtime
  proofs. See [download safety notes](docs/upstream-download-safety.md).
- No cloud endpoint, clipboard-context, typing-history or UI rewrite imported.
  All earlier v0.5.0 behavior remains.
- GGUF magic and size checks are sanity checks, not cryptographic validation.
  Existing caches retain the historical 85% size tolerance. A changed remote
  model during resumption cannot be detected without a trusted checksum/validator.
  Live Hugging Face downloads and real-model suggestions need owner testing.

## 0.5.0 — 2026-10-15

Upstream port round three from FuJacob/cotabby, merged into main as PR #6 and
shipped cumulatively with all five earlier ports.

### Added

- Port upstream [correctable-misspelling guard ([#814](https://github.com/FuJacob/cotabby/commit/ac2699e4ab40b68cf7429b7d13d5a7206c99dbbc))](docs/upstream-seam-guard.md):
  a pure post-generation `CompletionSeamGuard` now refuses three classes of
  visible glitch before display — junk punctuation runs ("....", "$$$$"),
  mid-word splices that turn the word being typed into a misspelling
  ("gre" + "atful"), and, when the completion starts a new word, a first word
  the spell backend can actually correct. The leading-word check is
  intentionally fail-open: names, jargon and model vocabulary without a
  replacement pass through. Windows registers no always-on spell checker
  equivalent, so the check is pluggable (`ISpellAssessor`); without one the
  guard stays at its pure junk-run rule and behavior is unchanged beyond junk
  runs. Spelling checks skip capitalized words, short joins, tokens with
  digits, and CJK text.
- Port upstream [Low Power Mode pause ([#812](https://github.com/FuJacob/cotabby/commit/d4c4d23410dc8a720c30725ae63451dad598f525))](docs/upstream-low-power-mode.md):
  a new opt-in **Pause in Low Power Mode** toggle in Settings → General.
  When enabled, new suggestion requests pause while the Windows energy saver
  is engaged (read via `GetSystemPowerStatus`, one cheap cached poll per
  evaluation, never throws). Off by default, matching upstream.
- Port upstream [held-presentation rapid-Tab acceptance ([#838](https://github.com/FuJacob/cotabby/commit/7724926b3e93f14e3b576ba46ff52c4f64d9712d))](docs/upstream-rapid-tab.md):
  while Cotabby's next overlay presentation is still in flight, a rapid
  follow-up Tab now accepts the tail Cotabby is about to paint instead of
  failing the stale-ghost check, tearing the session down, and leaking a real
  Tab into the host (which used to move focus to the page's next control).

### Fixed

- Preserve all earlier ports: full output-budget reservation (#851), partial
  GPU/request Performance pane (#858), credential-field protection (#848),
  opt-in double-tap acceptance (#840), and the cumulative insertion,
  clipboard, BlockInput and privacy regressions fixed on Windows in v0.3.0–
  v0.4.1.

### Verification

- 319 unit tests locally (281 baseline + 38 new: 31 seam-guard, 3 Low Power
  Mode, 2 rapid-Tab rig cases) and hosted Windows CI.
- Two timing-sensitive pre-existing tests flaked once on hosted CI and passed
  on rerun and deterministically in 30+ local runs; they are not related to
  this change set and are unchanged from v0.4.1.

### Known limits

- Physical keys, live-model suggestions, per-application accessibility, GPU
  accuracy and the real energy-saver engagement path remain owner-verified;
  CI uses synthetic input and a deterministic engine. The spell backend is
  not registered on Windows yet, so the new leading/seam checks only act when
  an `ISpellAssessor` is injected.
- Rejected captured keys are still not replayed; warnings make this visible
  without logging content.

## 0.4.1 — 2026-10-15

The v0.4.0 tag build was cancelled before publication when the final privacy
review found typed-character debug logging. v0.4.1 is the first published build
for this cumulative change set. No v0.4.0 release ZIP was published.

### Added

- Complete the global, opt-in [double-tap Tab acceptance port (#840)](https://github.com/FuJacob/cotabby/commit/3ad86f3ff0c7fa4abe250fde348611f162027650): first Tab accepts a word/phrase, second distinct Tab within 300 ms accepts the remainder once. Backtick remains the default; Shift+Tab stays navigation. Serialized acceptance preserves spacing and handles repeats, delayed/failed insertion, focus changes and disposal. See [scope and verification](docs/upstream-double-tap.md).
- Content-free application-log warnings for captured acceptance keys that cannot be inserted and are deliberately not replayed. No unsafe injection into an unknown foreground window.
- Actual Windows Settings dropdown/persistence and production text-inserter runtime regressions in both CI and the release workflow, in addition to nine synthetic hook/UIA cases.

### Fixed

- Stop recording typed-character codes in key diagnostics, including credential fields. Older builds' local `C:\tmp\cotabby-live.log` may contain reconstructable keystrokes: remove that old log when upgrading; no logs are included in this release ZIP.
- Prevent a retiring acceptance processor from draining a replacement queue started by a completion callback or concurrent keypress; queued recovery keys keep their own processor and spacing.
- Recheck field/process/credential ownership before the first overlay chunk, even when a focus-change notification has not arrived.
- Revalidate the actual focused UIA element and foreground process at production insertion dispatch; a stale target cannot intentionally direct text into the newly focused field.
- Keep input blocking, clipboard paste and unblocking on one STA thread instead of crossing async continuations, which could silently lose long completions or leave input blocked.
- Preserve non-text clipboard formats, restore an originally empty clipboard, and avoid replacing a clipboard changed by another application. If a format cannot be copied, refuse long insertion before modifying it.
- Respect SendInput's dispatched-event count rather than reporting success unconditionally. Finish cleanup after an irreversible dispatch even when cancellation arrives.
- Preserve all earlier ports: full output-budget reservation (#851), partial GPU/request Performance pane (#858), and credential-field protection (#848).

### Known limits

- Rejected captured keys are not replayed; that press can be lost. Warnings make this visible without logging its content.
- Physical keys, live-model suggestions, per-application accessibility and GPU accuracy still require owner testing. CI uses real Windows hooks/UIA with synthetic input and a deterministic engine; it is not live-model or universal host parity proof.

## 0.3.0 — 2026-10-13

### Added

- Port upstream [sign-in and verification-field protection (#848)](https://github.com/FuJacob/cotabby/commit/d81d304f1ea0a5b4bb5feff9b71407ebee56b13c):
  Cotabby leaves email, username, phone, one-time-code, card and password inputs
  alone. The Windows tracker decides from field metadata — password flag,
  whole-word accessible label (`Name`, `HelpText`, `LabeledBy.Name`) and bounded
  automation identifier — **before** reading any field text, and returns a
  snapshot with no text for a recognized field. A neutral single-line field may be
  read once for the address-shape fallback; rejected text never travels further.
  The gate applies to every caller: the request path, the trigger entry point (the
  post-exhaustion continuation previously bypassed the primary check), the
  accept/insert path, and the emoji trigger and commit.
- Port upstream [GPU usage in the Performance pane (#858)](https://github.com/FuJacob/cotabby/commit/8cdbea2d2619b0f89a73d46eb0bb856504d07343)
  as a partial Windows Performance pane (no CPU/RAM graphs): live Cotabby GPU
  share, busiest-engine machine GPU utilization and GPU memory read from the
  `GPU Engine` / `GPU Adapter Memory` performance counters, plus an opt-in log of
  per-request latency (timestamp, model, elapsed; newest 200 retained, off by
  default). Every GPU value is optional, so an unavailable counter set shows "no
  data" rather than a misleading zero, and sampling runs only while the pane is
  visible. Latency rows are recorded only for generations actually shown to the
  user.

- `tabby-2-plus`: Qwen3.5 4B Base Q4_K_M for general-purpose autocomplete.
- `tabby-2-code`: Qwen3.5 9B Coder Q4_K_S for programming-focused autocomplete.
- Project provenance, change boundaries, and AI-agent handoff documentation.
- `UPSTREAM_PORTING_PLAN.md`: staged plan and copy-paste prompt for selectively
  porting compatible improvements from the original Cotabby project.

### Changed

- Port upstream [full output-budget reservation (#851)](https://github.com/FuJacob/cotabby/commit/80f46e64c7a25c11f3f035c3db697612a7e4e868):
  reserve at least 50 output tokens, the full larger request allowance, and a
  64-token margin before rendering. Windows uses the loaded model's actual
  context size and tokenizer, including BOS and serialized separators.
- Trim low-priority prompt sections before caret text; preserve the caret tail
  without splitting UTF-16 surrogate pairs. Exhausted budgets produce no prompt.
- FIM prompt capacity now follows the loaded context rather than a fixed 4096.
- GPU readouts retain consecutive raw counter samples instead of discarding rate
  baselines, keep adapter/engine identity, and report unknown rather than a
  fabricated zero; a per-engine counter reset can no longer be hidden by growth
  on another engine.
- The release workflow verifies provenance, the full package manifest, the
  required native layout and the absence of model/log/secret files, and publishes
  a SHA-256 checksum beside the ZIP. The app reports its version from `VERSION`.
- Windows CI additionally runs a synthetic real-UI-Automation credential proof
  (password, username, verification-code and card fields must be refused with zero
  payload reads) and a GPU counter/persistence smoke test.

### Maintained

- Existing nano, mini, Gemma E2B, and Gemma E4B model choices.
- Folder-based self-contained Windows release packaging with native LLamaSharp
  runtime files beside the executable.
- Inference stays local: no telemetry, no cloud completion, no typing-history
  storage. Upstream's typing-history feature (#841) is deliberately not ported.

### Known limits

- GPU accuracy, per-adapter behavior and minimize/restore on real hardware are
  owner-verified only. Hosted CI proves API compatibility, packaging and the
  synthetic credential guards — not live readings or live autocomplete.
- Browser/application accessibility metadata varies; credential recognition is
  metadata-based and is not complete DOM/autofill parity.
- The local live log records rendered suggestions, not typed text, and should not
  be shared.
