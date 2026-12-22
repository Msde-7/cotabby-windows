# Cotabby project history and provenance

## Original project

Cotabby began as the macOS project [FuJacob/cotabby](https://github.com/FuJacob/cotabby).
The original application used Swift, SwiftUI/AppKit, the macOS Accessibility API,
and local Apple/llama-based completion engines.

## Windows port

This repository started from [Msde-7/cotabby-windows](https://github.com/Msde-7/cotabby-windows).
The Windows port replaces the macOS platform layer with:

- WPF for the desktop UI and settings windows;
- Windows UI Automation for focused-field and caret tracking;
- `SetWindowsHookEx` for the global keyboard hook;
- `SendInput` and UIA text APIs for insertion;
- LLamaSharp/llama.cpp with CPU and Vulkan backends for local inference;
- `H.NotifyIcon` for the Windows system tray.

## This fork

This fork is maintained at [pupontech/cotabby-windows](https://github.com/pupontech/cotabby-windows).
The fork currently adds:

1. A reliable folder-based self-contained Windows x64 release format. The native
   LLamaSharp DLLs remain under `runtimes\win-x64`, avoiding single-file native
   loading failures.
2. A GitHub Actions workflow that tests, publishes, zips, and attaches releases.
3. Current model choices: Qwen3.5 4B Base for general use and Qwen3.5 9B Coder
   for programming, while retaining the existing Qwen and Gemma choices.
4. Documentation and an AI-agent handoff contract in `AGENTS.md`.
5. Selective ports of upstream `FuJacob/cotabby` fixes, including the December
   2026 sync (`#917`, `#919`, `#921`, `#923`, `#929`, `#930`, `#981`, `#867`).

## Retype engine

Typo correction uses the vendored offline Rust engine from
[uriva/retype](https://github.com/uriva/retype) v0.3.4 (commit `1c2002fb`, MIT
License, Copyright (c) 2026 Uri Valevski). Sources live under
`native/cotabby-retype` and build as `cotabby_retype.dll`, which C# calls
through P/Invoke. Upstream network update checks, issue reporting, system-tray
UI, autostart, and OS hook daemon modules are omitted, so the engine has no
network or telemetry modules and inference stays local. Model files under
`native/cotabby-retype/models` ship as `Resources/RetypeModels` content.

## Change boundaries

The fork keeps inference local. Model files are downloaded from Hugging Face only
when the user explicitly selects a model; no application telemetry or cloud
completion service has been added.
