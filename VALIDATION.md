# SAZ-PKG 1.0.0 — independent verification checklist

- [x] Original header checksums, all entries' metadata checksums, and payload bounds.
- [x] Preserve original filenames and signed key-loading behavior.
- [x] Stacked prefix and full-stream decryption, then zlib decompression.
- [x] All 41,382 installed payloads verified against original size + MD5.
- [x] Empty-resource special case; four empty package placeholders not miscounted as archives.
- [x] Independent synthetic encoder and 75 passing CLI regression/security cases.
- [x] Two unsupported file-symlink setup tests explicitly skipped; no elevation attempted.
- [x] Actual directory-junction and concurrent destination/parent tests passed.
- [x] Generated crypto tables; no runtime game-EXE dependency or hardcoded package password.
- [x] Unknown modes rejected, decompression and metadata budgets, source/output isolation.
- [x] Standalone Windows x64 executable with .NET notices; no proprietary assets in release.
- [x] Chinese interactive drag/drop-style menu exercised in a real PTY; verification and clean exit passed.

- [x] All 41,382 resources actually written and atomically committed.
- [x] Independent Python reread: exact 41,382-file set, no missing/extra files, all sizes and MD5 matched.
- [x] All 104 original package SHA-256 values unchanged after extraction; original EXE hash unchanged.

The original v1.0.0 acceptance run recorded:

- 100 valid v3 archives and 4 empty placeholders; 41,382 resources.
- 41,382 payload MD5 matches; full verification took about 16 seconds on a
  warmed source set.
- 41,382 files actually committed; independent disk reread found no missing,
  extra, or mismatching files.
- About 1,555 seconds for durable extraction and 444 seconds for the independent
  reread. Those are local observations, not performance guarantees.
- 75 synthetic CLI cases passed and 2 file-symlink setup cases were skipped in
  the original run; directory-junction and concurrent-publication cases passed.
- All 104 source package SHA-256 values and the original game executable hash
  were unchanged by the read-only run.

These checks concern offline resource extraction, not game/editor compatibility
or asset licensing. The game files and extracted resources used for the run are
not included in the repository. The synthetic suite under `tests/` can be run
without any game data.
