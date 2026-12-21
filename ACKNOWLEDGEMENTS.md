# Acknowledgements

SAZ-PKG is an independent community interoperability project. It is not
affiliated with, sponsored by, or endorsed by any person or project below.
Some names are listed because their public work informed the format research;
inclusion does not imply that their code or assets were copied. License
details are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Software and standards

- **The `.NET` team and Microsoft** — for the .NET 8 runtime, base class
  library, and the self-contained Windows launcher tooling. Relevant Microsoft
  license and third-party notices are included in the release.
- **The Python Software Foundation and Python contributors** — for the standard
  library used by the synthetic test generator and test runner.
- **Patrik Ekdahl and Thomas Johansson** — designers of the public SNOW stream
  cipher family (SNOW 2.0, 2002). The package cipher is a SAZ-specific additive
  variant; `Cipher.cs` is an independent implementation and not a copy of a
  SNOW reference implementation.
- **Joan Daemen and Vincent Rijmen** — designers of Rijndael / AES. The AES
  S-box values used by the cipher are generated from the public GF(2^8)
  algebraic definition in FIPS 197.
- **Jean-loup Gailly and Mark Adler** — authors of zlib, the public DEFLATE /
  zlib stream format used by compressed package resources (implemented here
  through .NET's runtime compression API).
- **Ronald L. Rivest** — designer of MD5, the integrity value stored in the
  verified package entries and checked before output publication.
- **National Institute of Standards and Technology (NIST)** — publisher of
  FIPS 197 (AES) and FIPS 180-4 (SHA family), whose public constructions are
  used for standard primitives.

## Research and validation

- **Ghidra 12.1.2 (NSA)** — used as a static-analysis research tool for the
  original format investigation. Ghidra is Apache-2.0 licensed and is neither
  bundled nor required at run time.
- **The SAZ modding community and the game's rights holders** — for the game
  and wider ecosystem this interoperability tool was written for. No game
  files, models, textures, archives, or other original game assets are
  distributed in this repository or its release archives.
- **Independent testers and reviewers** — for exercising the synthetic test
  matrix, reviewing failure handling, and reporting compatibility limits.

## Feedback and corrections

If you believe a project or person should be added or credited differently,
please open an issue or contact the repository owner. Attribution corrections
are welcome and can be made without changing the tool's behavior.
