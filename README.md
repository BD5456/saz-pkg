# SAZ-PKG

**Offline, read-only extractor for the verified SAZ v3 `.pkg` package profile.**

SAZ-PKG opens the package index, verifies entries, and extracts original resource
bytes to a separate directory. It does not launch or patch the game, read game
memory, contact a server, or need a separate key file. A self-contained Windows
x64 executable is published on the [Releases](../../releases) page.

[中文说明](README.zh-CN.md) · [Format notes](FORMAT.md) · [Validation summary](VALIDATION.md) · [MIT License](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md) · [Acknowledgements](ACKNOWLEDGEMENTS.md)

## Features

- `info`, `list`, `verify`, and `extract` commands with machine-readable JSON.
- Include/exclude glob filters and verified resume.
- Size + MD5 verification before each atomically published output file.
- Does not overwrite existing outputs; unknown package versions and modes fail
  closed instead of guessing.
- Path-traversal, Windows device-name, symlink/reparse-point, output collision,
  and source/output overlap protections.
- Real acceptance set: **100 v3 archives + 4 zero-byte placeholders**, **41,382
  resources**, **14,718,775,023 uncompressed bytes**, with all payloads checked
  and independently reread after extraction.

The tool only extracts original `.ltb`, `.dtx`, `.mtr`, and other stored
resources. It does **not** convert models, repack, or claim game-runtime
compatibility.

## Quick start

Download and unpack the Windows x64 ZIP from
[Releases](../../releases). Keep the original package **basenames**; resource
content keys depend on the filename.

```powershell
# Inspect an archive or a directory of archives
.\SAZ-PKG.exe info "D:\Games\SAZ\Game"

# Fully verify every payload without writing assets
.\SAZ-PKG.exe verify "D:\Games\SAZ\Game" --report "D:\SAZ-verify.json"

# Extract models, textures, and materials to a separate directory
.\SAZ-PKG.exe extract "D:\Games\SAZ\Game" --out "D:\SAZ-assets" `
  --include "*.ltb" --include "*.ltc" --include "*.dtx" --include "*.mtr" --resume

# Machine-readable index listing
.\SAZ-PKG.exe list "D:\Games\SAZ\Game" --json
```

Run `SAZ-PKG.exe --help` for the complete option list.

- `--include` is repeatable; multiple filters are OR-ed. `--exclude` takes
  precedence. Matching is case-insensitive, and `*` also spans path separators.
- By default, matching relative paths are merged across packages. Same-name or
  case-only conflicts are refused; use `--per-package` when you need a separate
  output tree per archive.
- Directory input is non-recursive unless `--recursive` is passed. Reparse
  points are not followed.
- `--workers` defaults to up to four archives in parallel; use `--workers 1` on
  a mechanical disk.
- `--hash-packages` adds source-package SHA-256 values to the report, at the
  cost of reading the source again.
- `--report` refuses to overwrite an existing report. Use a new filename when
  repeating a run.
- Default safety budgets: 2048 MiB per file, 64 GiB total; 128 MiB / 250,000
  entries per package index and 512 MiB / 1,000,000 entries per run. Oversized
  input is rejected.
- `Ctrl+C` requests cancellation. Outputs that were already verified stay in
  place; publication is per file, not a single transaction for the whole
  directory. A killed process or power loss can leave `.sazpkg-*.tmp`; those
  files are not verified outputs. Normal errors and cancellation clean up the
  current temporary file.
- Exit codes: `0` success, `1` data/I/O error, `2` usage error, `130` cancelled.

## Scope and safety

Supported: the SAZ v3 containers used by the verified installation, flags
`0..7` without encryption, stacked first-1024-byte/full-stream decryption, and
zlib-compressed entries. Production data used flags 6 and 7 (stacked layers),
with no chunk digests. Synthetic fixtures also exercise flags 0..7 and several
malformed-input paths.

Not supported: v4 or unknown versions, unknown flags, chunk digests, other
numeric key modes, and nonzero IVs. These fail closed rather than emitting
unverified output. The tool is not a universal `.pkg` extractor and makes no
claim about other games or future SAZ builds.

The extractor writes nothing inside the source/game directory. It refuses paths
that escape the destination, absolute/UNC paths, ADS and Windows device names,
dangerous trailing characters, file/directory collisions, and overlapping
source/output trees. The output writer holds parent-directory handles and
publishes a file under its final name only after its size and MD5 are verified.

## Build and test

Requires the .NET 8 SDK. The source tree uses no third-party NuGet libraries;
the self-contained Windows build pulls the official .NET runtime/host packs
from NuGet. The built tool never accesses the network.

```powershell
# Publish a self-contained Windows x64 executable and copy source/docs beside it
powershell -NoProfile -File .\scripts\build.ps1

# Python 3.10+ synthetic integration suite (no game resources required)
python -X utf8 -B .\tests\test_tool.py --exe .\dist\SAZ-PKG-1.0.0-win-x64\SAZ-PKG.exe
```

The synthetic suite generates its own reference archives, including Unicode
names, boundary lengths, flags 0..7, malformed input, collision checks, and
atomic-output races. Two Windows file-symlink setup tests may be skipped unless
the account has symlink privilege; directory-junction and concurrent-publish
tests still run without elevation. Tests leave a small isolated directory under
`research/test-runs` by default; `--work-root` selects another location.

The original v1.0.0 acceptance set and numbers are recorded in
[VALIDATION.md](VALIDATION.md). Game files and extracted assets are not part of
this repository or release archives.

## Technical notes

[FORMAT.md](FORMAT.md) documents the independently implemented container
profile: filename-derived masks and password, index layout, additive cipher
state, residue/word-loading quirks, stacked filters, zlib handling, and
fail-closed boundaries. It is an interoperability note, not game source or
decompiled engine code.

## License

Original source is released under the [MIT License](LICENSE). The ZIP release
also contains the .NET runtime license and third-party notices under
`licenses/`. This license covers the software, not game resources: SAZ assets
and trademarks remain with their respective rights holders.

[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) records the .NET notice,
SNOW 2.0 / AES algorithm background, and the scope of the format work. No
third-party source implementation is bundled.
[ACKNOWLEDGEMENTS.md](ACKNOWLEDGEMENTS.md) lists the wider set of contributors,
algorithm designers, standards, tools, and community projects credited by this
work.
