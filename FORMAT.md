# SAZ v3 package profile — reproducible format notes

Scope: the verified 100-archive set whose 41,382 resources passed complete
size and MD5 checks. All integers below are little-endian unless stated otherwise.
This is an independently implemented format description, not exported game source.
The original program is not needed to run the extractor.

## Prefix and embedded password

1. Lowercase the package **basename, extension included**. Sum its UTF-16 code units as `S`.
2. The initial mask has `N = S % 312 + 30` bytes. Interpret each mask byte as signed int8 and arithmetic-shift right once.
3. At offset `N`, decode a byte version by XOR with the low 8 bits of mask[0]. Only v3 is accepted.
4. Decode the following u32 password length by XOR with the sign-extended mask[0].
5. Decode that many u16 password units by XOR with `mask[i % N] & 0xffff`.
6. The following eight encrypted bytes are `(header_checksum, entry_count)`.

Let `C = lowercase_basename + password` (UTF-16 code units). Generate 16 header-key bytes:

```
K[i] = (low8(C[i % len(C)]) + i) mod 256
```

Decrypt the header with the cipher below. Its checksum is the u32 sum of:
**raw encoded** version byte, raw encoded length, all raw encoded password u16 units,
and the decoded entry count. Do not checksum the decoded password instead.

## Index

Skip `(3*S) % 212 + 33` bytes after the eight-byte header. A fresh cipher uses:

```
K[i] = ((2 + i % 3) * low8(C[len(C)-1-(i % len(C))]) + i) mod 256
```

Entries are consecutive, without per-entry word alignment:

| Field | Encoding |
|---|---|
| filename length | u32, number of UTF-16 code units |
| original filename | length * 2 bytes, strict UTF-16LE |
| entry checksum | u32 |
| flags | u32 |
| relative payload page | u32, units of 1024 bytes |
| uncompressed size | u32 |
| stored size | u32, includes cipher word padding |
| chunk size | u32 |
| chunk digest count | u32 |
| chunk digests | count * 16 bytes |
| resource MD5 | 16 bytes |
| optional metadata | 32 bytes only when flags & 0x10 |

Entry checksum is the wrapping u32 sum of the six scalar fields following the checksum
(flags through digest count), plus every digest, MD5, and optional metadata **byte**.
The filename and its length are not included in this checksum.

```
data_base = align1024(index_start + align4(decoded_index_bytes_consumed))
entry_start = data_base + page * 1024
```

Count only bytes consumed by the metadata parser, not buffered/decrypted read-ahead.
Check every entry range against the physical source length before extraction.

## Cipher details which must not be "corrected"

The state generation resembles SNOW 2.0, but the native package uses additive words:

```
plaintext_u32 = (ciphertext_u32 - keystream_u32) mod 2**32
```

It is **not XOR**. Data words are little-endian.

Load the 16 key bytes with the native signed-char OR quirk:

```
W = ((b0 << 24) | (int8(b1) << 16) | (int8(b2) << 8) | int8(b3)) mod 2**32
```

Reverse the four W words into `k`, then initialize ascending state positions:
`~k, k, ~k, k`. Start FSM registers at zero; perform 32 feedback initialization
clocks and drop one subsequent normal clock. The verified content profile uses a zero IV.

A clock computes `F = ((s15 + R1) mod 2**32) XOR R2`, then advances the FSM with
`new_R1 = (R2 + s5) mod 2**32` and the AES S-box/MixColumns transform of old R1.
The LFSR feedback is:

```
v = (s0 << 8) XOR MULa[s0 >> 24] XOR s2 XOR (s11 >> 8) XOR DIVa[s11 & 255]
z = F XOR s0
```

Truncate shifts to 32 bits. XOR F into v only during initialization. Shift the
16-word register and append v. Preserve partial decrypted words across arbitrary reads.

All lookup tables are generated algebraically, never read from the game EXE:
- SNOW GF(256) reduction constant `0xa9`.
- MULa powers `(23,245,48,239)`, high byte to low byte.
- DIVa powers `(16,39,6,64)`.
- AES S-box standard GF reduction `0x1b`.
- T0 byte layout `[3*S, S, S, 2*S]`; T1..3 rotate left by 8,16,24 bits.
- `mix(x) = T0[x&255] ^ T1[(x>>8)&255] ^ T2[(x>>16)&255] ^ T3[x>>24]`.

## Resource decoding

Use the **exact original index filename**, without lowercasing or normalizing its separators.
The default-profile 16-byte content key is:

```
K[i] = ((MD5[i] + 2 + i%5) * low8(filename_utf16[i % name_units]) + i) mod 256
```

Signed-byte intermediates yield the same low-byte result here; the signed **word
loading** above remains essential.

The resource flags select stacked filters, not mutually exclusive modes:

1. `flags & 4`: subtract an independently initialized content cipher from the first 1024 bytes only.
2. `flags & 2`: subtract a fresh content cipher from the entire stored stream.
3. `flags & 1`: decode a zlib-wrapped DEFLATE stream (not raw DEFLATE).

Thus flags **6 and 7 apply two cipher layers to the first 1024 bytes**. A single
layer may look cryptographically plausible but cannot pass the original MD5.
Stored cipher streams are padded to a four-byte boundary. Discard only alignment
padding, and require the exact uncompressed size and expected MD5. For compressed
entries, the tool also checks the Adler-32 trailer within the last 4..7 stored bytes.
Padding byte values are not assumed to be zero.

Special case verified on 83 original entries: when both sizes are zero, the file
is empty even if the compression flag is set. There is no zlib header or trailer;
validate the MD5 of the empty string instead.

## Deliberate support boundaries

The generic v3 index parser can describe optional metadata and digest vectors, but
production extraction refuses flags outside 0..7 and any nonzero chunk metadata.
Other content-key modes, nonzero IV, and v4/ChaCha branches are not advertised as
supported. Never silently switch algorithms, guess keys until a magic header appears,
or emit a file whose MD5 did not pass.

## Provenance

This note was written from the observable on-disk format, controlled changes to
synthetic fixtures, and full size/MD5 validation of the original resources. No
game executable, decompiled game code, or game asset is required at run time or
included in the source repository. Correctness evidence is the independent
synthetic encoder plus the verification summary in `VALIDATION.md`.
