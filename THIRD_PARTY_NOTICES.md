# Third-party notices and provenance

Reviewed for SAZ-PKG 1.0.0 on 2026-12-22.

## .NET runtime and launcher

The Windows release is a self-contained .NET 8 application. Microsoft's .NET
runtime license and third-party notices are distributed with the release under
`licenses/` (`DOTNET-LICENSE.txt` and `DOTNET-THIRD-PARTY-NOTICES.txt`).

The original source uses only the .NET base class library and Win32 file APIs;
there are no third-party NuGet libraries in `SazPkg.csproj`. The synthetic test
suite uses only the Python standard library and generates its own inputs.

## Cipher background

The package cipher implemented in `src/SazPkg/Cipher.cs` is a **SAZ-specific,
additive SNOW-derived construction**, not the standard SNOW wire cipher. The
public SNOW 2.0 design, by Patrik Ekdahl and Thomas Johansson, informed the
format analysis. The C# code is an independent implementation; no third-party
SNOW implementation, lookup table dump, or game executable code is included.

The AES S-box constants generated at startup follow the published Rijndael /
AES algebraic definition (FIPS 197). They are generated in code from GF(2^8)
arithmetic rather than copied from another implementation.

## Provenance and scope

The package layout and cipher details in `FORMAT.md` were derived from
on-disk format observations and controlled synthetic fixtures, with full
size/MD5 validation against the locally held original resources. No game
executable, decompiled game code, or game asset is required at run time or
included in this repository or release archives.

The MIT license in [LICENSE](LICENSE) covers this project's original software
code only. SAZ game assets and trademarks remain with their respective rights
holders.
