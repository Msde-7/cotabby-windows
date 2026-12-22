# Third-party notice: uriva/retype (Rust engine)

`native/cotabby-retype` vendors the offline language-detection and neural typo-correction
engine and model files from [uriva/retype](https://github.com/uriva/retype) (`v0.3.4`, commit
`1c2002fb`), licensed under the MIT License (see `LICENSE-MIT`).

Network update checks, issue reporting, system-tray UI, autostart, and OS hook daemon modules
from upstream `uriva/retype` are omitted so that Cotabby keeps a single keyboard hook, a single
credential-field policy gate, and strictly local inference with zero telemetry or cloud calls.
