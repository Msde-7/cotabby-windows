# retype-export

Development-only tools that convert the pinned
[`pupontech/retype`](https://github.com/pupontech/retype) reference implementation into
Cotabby's compact, versioned `.cbin` correction resources and parity fixtures. This tool is
not shipped and is never run by the build. The generated resources under
`src/Cotabby.Core/Resources/Correction/` and fixtures under
`tests/Cotabby.Core.Tests/Correction/Fixtures/` are committed.

## Requirements

- Python 3.11+ with `numpy` and `wordfreq` installed (the resources were generated with
  numpy 2.5.5 and wordfreq 3.1.1).
- A retype checkout at the pinned commit `5f7fb01f5a3bfd71617de9431a0086f942007765`
  (the exporter refuses any other commit unless `--allow-different-commit` is passed).

## Commands

Run from the repository root:

```bash
python tools/retype-export/export_models.py \
  --retype /path/to/retype \
  --out src/Cotabby.Core/Resources/Correction

python tools/retype-export/export_fixtures.py \
  --retype /path/to/retype \
  --out tests/Cotabby.Core.Tests/Correction/Fixtures
```

Then run the Core tests to verify the C# port against the regenerated fixtures and
`manifest.json` checksums:

```bash
dotnet test tests/Cotabby.Core.Tests/Cotabby.Core.Tests.csproj -c Release
```

## What is generated

`export_models.py` writes:

```
Resources/Correction/
  manifest.json          schemaVersion, pinned retype commit, wordfreq version, SHA-256s
  NOTICE.md              retype MIT notice and wordfreq data attribution
  en/ + he/
    char_lm.cbin         CharGRU: vocab, embedding, GRU weights, output head
    typo_mlp.cbin        TypoMLP: feature mean/std, weights, biases, threshold
    ctx_lm.cbin          ContextGRU: BPE vocab/merges, int8 weights + row scales, layer norm
    wordfreq.cbin.gz     index vocabulary + Zipf scores, rounded wordfreq Zipf map,
                         prefix and common-prefix sets
```

The CBin format is a magic + version + explicit section table (dtype, rank, dims, offset,
byte length) with little-endian row-major data. `wordfreq.cbin.gz` is gzip-compressed with a
zero mtime so regenerated files are reproducible. `wordfreq` data is stored only as
word-to-Zipf entries; Python and the wordfreq package are not needed at runtime.

`export_fixtures.py` writes golden vectors (CharGRU, BPE, ContextGRU, TypoMLP, keyboard
aligner, skip-bigram retrieval, typo engine, word decision corpus) and zero-false-positive
word lists into `tests/Cotabby.Core.Tests/Correction/Fixtures/`.
