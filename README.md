<p align="center">
  <img height="140" alt="Cotabby logo" src="docs/images/logo.png" />
</p>

<h1 align="center">Cotabby for Windows</h1>

<p align="center">Local neural typo correction and ghost-text autocomplete for Windows 10 and 11.</p>

<p align="center">
  <a href="https://github.com/pupontech/cotabby-windows/releases/latest"><img alt="Latest Release" src="https://img.shields.io/github/v/release/pupontech/cotabby-windows" /></a>
  <a href="LICENSE"><img alt="License AGPL v3" src="https://img.shields.io/badge/license-AGPL--3.0-blue.svg" /></a>
  <img alt="C#" src="https://img.shields.io/badge/C%23-.NET%209-512BD4?logo=dotnet&amp;logoColor=white" />
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-lightgrey" />
</p>

<p align="center">
  <sub>Maintained fork at <a href="https://github.com/pupontech/cotabby-windows">pupontech/cotabby-windows</a>, built on <a href="https://github.com/Msde-7/cotabby-windows">Msde-7/cotabby-windows</a> (the Windows port of <a href="https://github.com/FuJacob/cotabby">FuJacob/cotabby</a> for macOS).</sub>
</p>

Cotabby runs in your Windows system tray and works inside normal text fields across Notepad, browsers, Slack, Outlook, VS Code, and most other desktop apps. Everything runs locally on your PC by default, with no account and no telemetry.

## How it works

Typing goes through two separate stages, in order, and you can turn either one on or off on its own.

1. **Neural typo correction runs first.** When you finish an English or Hebrew word, Cotabby checks it with small built-in offline neural models ported from [retype](https://github.com/uriva/retype). If the word is misspelled, Cotabby replaces it automatically after Space (or shows a green fix you accept with `Tab` if auto-fix is off). If the neural engine keeps the word as-is, Cotabby leaves it alone. The old dictionary/SymSpell autocorrect fallback is removed from typo correction.
2. **Full autocomplete runs second.** Only after step 1 passes, Cotabby predicts the next words or sentence as gray ghost text using a local GGUF base model (or an optional OpenAI-compatible server you point it at). Press `Tab` to take one word, `` ` `` to take the whole suggestion, or keep typing to ignore it.

Turn **Full autocomplete** off if you only want typo fixes. Cotabby unloads the local LLM from memory, skips loading it on startup, stops screen OCR, and leaves neural typo correction running on its own.

<div align="center">

| Both stages on | Neural typo correction only |
|:---:|:---:|
| <img src="docs/images/settings-writing.png" alt="Writing settings with both stages enabled" width="460" /> | <img src="docs/images/settings-writing-neural-only.png" alt="Writing settings in neural typo correction only mode" width="460" /> |

</div>

You can toggle either stage from **Settings -> Writing** or straight from the system tray menu.

<p align="center">
  <img src="docs/images/tray-menu.png" alt="Cotabby system tray menu" width="231" />
  &nbsp;&nbsp;&nbsp;&nbsp;
  <img src="docs/images/settings-home.png" alt="Cotabby Home settings screen" width="560" />
</p>

## What this fork changes

This fork tracks `Msde-7/cotabby-windows` and adds a set of changes aimed at fast daily typing on Windows:

- Built-in English and Hebrew neural typo engine (CharGRU, TypoMLP, ContextGRU/BPE, keyboard aligner, and skip-bigram index) ported from `retype` and wired as the only typo-correction engine, with no SymSpell autocorrect fallback.
- Automatic English and Hebrew typo fixes enabled by default before completion, with short Windows replacements sent in a single batched `SendInput` call.
- A separate **Full autocomplete** switch (`CompletionsEnabled`) in **Settings -> Writing** and the tray menu. Turning it off unloads the local completion model, stops screen OCR, skips completion prefetching and post-correction `Tab` capture, and greys out the completion-only settings below it.
- Warm cream (light) and warm charcoal (dark) Settings theme with an orange `#DD6528` accent, a live summary row at the top of **Writing**, automatic scroll-to-top when switching panes, dimmed disabled rows, and working UI Automation `TogglePattern` support.
- Four small dense base models added to the model picker (`SmolLM2 135M`, `Granite 4.0 350M`, `SmolLM2 360M`, `Qwen 2.5 0.5B`) alongside `Cotabby Nano`, `Mini`, `Base`, and `Pro`.
- Chat-completions instructions sent as a system message on OpenAI-compatible endpoints to prevent prompt echoes, theme-matched wrapping suggestion cards, and a Win32 `PostThreadMessageW` fix for the keyboard hook watchdog.
- Ready-to-run self-contained Windows x64 ZIP builds published by GitHub Actions, verified byte-for-byte with SHA-256 checksums.

## Install

Download the latest ZIP from [GitHub Releases](https://github.com/pupontech/cotabby-windows/releases/latest) (`Cotabby-win-x64-v*.zip`).

1. Extract the ZIP into a new folder (for example `%LOCALAPPDATA%\Programs\Cotabby`).
2. Keep the `runtimes\win-x64` folder next to `Cotabby.exe`. Don't move `Cotabby.exe` out on its own, because LLamaSharp loads its native CPU and Vulkan DLLs from there.
3. Run `Cotabby.exe` as a standard user. You don't need administrator rights or a separate .NET install.

Windows apps running as administrator (such as Task Manager or an admin terminal) block normal user processes from reading or typing into them, so Cotabby stays quiet there.

Settings are stored in `%APPDATA%\Cotabby\settings.json`, downloaded GGUF models in `%LOCALAPPDATA%\Cotabby\models`, and logs in `%LOCALAPPDATA%\Cotabby\logs`.

## Everyday controls and tools

| Key | What it does |
| --- | --- |
| `Tab` | Accept the next word (or phrase in Phrase mode), or apply a green typo fix |
| `` ` `` (backtick) | Accept the entire ghost-text suggestion |
| `Esc`, `Enter`, or keep typing | Dismiss the suggestion |

Every key can be rebound under **Settings -> Shortcuts**, with optional per-app overrides, double-tap `Tab` to accept the whole suggestion, and a global on/off shortcut.

Cotabby also includes an inline emoji picker (type `:wave` and confirm with `Tab` or `:`) and `/` slash macros for quick math, unit and currency conversions, dates, and random values. Both follow your pause and blocked-app settings.

<div align="center">

| Engine & Model | Appearance |
|:---:|:---:|
| <img src="docs/images/settings-engine.png" alt="Engine and Model settings" width="450" /> | <img src="docs/images/settings-appearance.png" alt="Appearance settings" width="450" /> |

| Shortcuts | Emoji picker |
|:---:|:---:|
| <img src="docs/images/settings-shortcuts.png" alt="Shortcut settings" width="450" /> | <img src="docs/images/emoji-picker.png" alt="Inline emoji picker" width="220" /> |

</div>

## Models and engines

Pick your completion backend under **Settings -> Engine & Model**. The neural typo models for English and Hebrew are already bundled inside the app (~9 MB total), so you only need a GGUF download or endpoint if you keep **Full autocomplete** turned on.

The local engine runs GGUF *base* models through [llama.cpp](https://github.com/ggerganov/llama.cpp) using Vulkan on the GPU when available, falling back to CPU when needed. You can also drop any `.gguf` file into `%LOCALAPPDATA%\Cotabby\models` (or set `COTABBY_MODELS_DIR`), switch models automatically between battery and plugged-in power, or connect to an OpenAI-compatible server such as Ollama. API keys are encrypted with Windows DPAPI for your account.

| Model | ID | File | Size | Context | Source |
| --- | --- | --- | --- | --- | --- |
| SmolLM2 135M | `smollm2-135m` | `SmolLM2-135M.Q8_0.gguf` | ~138 MB | 4096 | [Hugging Face](https://huggingface.co/mradermacher/SmolLM2-135M-GGUF) |
| Granite 4.0 350M | `granite-4.0-350m` | `granite-4.0-350m-base-Q6_K.gguf` | ~279 MB | 4096 | [Hugging Face](https://huggingface.co/ibm-granite/granite-4.0-350m-base-GGUF) |
| SmolLM2 360M | `smollm2-360m` | `SmolLM2-360M.Q6_K.gguf` | ~350 MB | 4096 | [Hugging Face](https://huggingface.co/mradermacher/SmolLM2-360M-GGUF) |
| Qwen 2.5 0.5B | `qwen-2.5-0.5b` | `Qwen2.5-0.5B.Q4_K_M.gguf` | ~379 MB | 4096 | [Hugging Face](https://huggingface.co/mradermacher/Qwen2.5-0.5B-GGUF) |
| Cotabby Nano | `tabby-2-nano` | `Qwen3.5-0.8B-Base.i1-Q6_K.gguf` | ~0.6 GB | 4096 | [Hugging Face](https://huggingface.co/mradermacher/Qwen3.5-0.8B-Base-i1-GGUF) |
| Cotabby Mini (default) | `tabby-2-mini` | `Qwen3.5-2B-Base.i1-Q4_K_M.gguf` | ~1.3 GB | 4096 | [Hugging Face](https://huggingface.co/mradermacher/Qwen3.5-2B-Base-i1-GGUF) |
| Cotabby Base | `tabby-2-base` | `gemma-4-E2B.i1-Q6_K.gguf` | ~3.9 GB | 4096 | [Hugging Face](https://huggingface.co/mradermacher/gemma-4-E2B-i1-GGUF) |
| Cotabby Pro | `tabby-2-pro` | `gemma-4-E4B.i1-Q4_K_M.gguf` | ~5.3 GB | 4096 | [Hugging Face](https://huggingface.co/mradermacher/gemma-4-E4B-i1-GGUF) |

## Privacy

- Inference stays local by default. The only network traffic on a local setup is downloading a model you explicitly pick.
- No analytics, telemetry, or crash uploads exist anywhere in the app.
- Password, sign-in, verification, and payment-identity fields are detected from field metadata before Cotabby reads any text, and left alone across completions, typo correction, and the emoji picker. Terminals are skipped by default too.
- Screen context uses local Windows OCR in memory and discards pixels immediately. Turning **Full autocomplete** off stops screen OCR completely.
- Clipboard content marked private by password managers is ignored, and pasting long completions restores your previous clipboard contents.
- Standard logs record timings and counts without typed text. Text logging only turns on if you set `COTABBY_DEBUG_LOG=1` yourself.
- Turning Cotabby off or pausing it stops focus tracking until you turn it back on.

## Building from source

You need Windows 10 (2004+) or Windows 11 on x64 and the [.NET 9 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/pupontech/cotabby-windows.git
cd cotabby-windows
dotnet restore Cotabby.sln
dotnet test tests\Cotabby.Core.Tests\Cotabby.Core.Tests.csproj -c Release --no-restore
dotnet test tests\Cotabby.Inference.Tests\Cotabby.Inference.Tests.csproj -c Release --no-restore
dotnet build src\Cotabby.App\Cotabby.App.csproj -c Release --no-restore
```

To package the folder-based self-contained release (do not publish as single-file, because LLamaSharp needs `runtimes\win-x64` intact):

```powershell
dotnet publish src\Cotabby.App\Cotabby.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o artifacts\Cotabby-win-x64
```

Repo layout:

```text
src/
  Cotabby.Core/        Pipeline logic, neural typo engine, prompt/output policies, emoji, macros.
  Cotabby.Inference/   LLamaSharp runtime, OpenAI-compatible endpoint client, model downloader.
  Cotabby.Win32/       UI Automation focus tracking, keyboard hook, batched SendInput insertion, DPAPI.
  Cotabby.App/         WPF tray app, settings UI, ghost-text overlay, first-run welcome flow.
tests/                 xUnit tests for Core and Inference/Win32.
tools/                 Smoke tools and the retype model export scripts.
```

See [PROJECT_HISTORY.md](PROJECT_HISTORY.md), [CHANGELOG.md](CHANGELOG.md), and [docs/retype-neural-correction-architecture.md](docs/retype-neural-correction-architecture.md) for provenance, release notes, and correction architecture details.

## Acknowledgments and license

- [Cotabby](https://github.com/FuJacob/cotabby) by FuJacob, jam-cai, and akramj13 for the original macOS app and suggestion pipeline.
- [Msde-7/cotabby-windows](https://github.com/Msde-7/cotabby-windows) for the native Windows port.
- [retype](https://github.com/uriva/retype) (MIT) and `wordfreq` for the English and Hebrew neural typo models and frequency lexicons.
- [llama.cpp](https://github.com/ggerganov/llama.cpp) and [LLamaSharp](https://github.com/SciSharp/LLamaSharp) for local model inference.
- [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon) for the system tray integration, [GitHub gemoji](https://github.com/github/gemoji) for emoji data, and [SymSpell](https://github.com/wolfgarbe/SymSpell) for mid-word completion dictionaries.

Licensed under [GNU AGPL v3.0](LICENSE). Third-party notices are in [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
