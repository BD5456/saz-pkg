# SPDX-License-Identifier: MIT
"""Independent fixture encoder: shift-register oracle, generated tables, no game files.

Fixtures generated here are deliberately NOT a supported package-repacking product.
The encoder is test-only and models the verified v3 zero-IV/default-key profile.
"""
from __future__ import annotations
from dataclasses import dataclass
import hashlib
import random
import struct
import zlib

MASK = 0xffffffff

def multiply(a, b, polynomial=0x1b):
    value = 0
    while b:
        if b & 1:
            value ^= a
        a = ((a << 1) ^ (polynomial if a & 128 else 0)) & 255
        b >>= 1
    return value

def xtime_power(value, n):
    for _ in range(n):
        value = ((value << 1) ^ (0xa9 if value & 128 else 0)) & 255
    return value

def aes_box(value):
    inverse = 0 if not value else 1
    if value:
        for _ in range(254):
            inverse = multiply(inverse, value)
    rotated = lambda n: ((inverse << n) | (inverse >> (8 - n))) & 255
    return inverse ^ rotated(1) ^ rotated(2) ^ rotated(3) ^ rotated(4) ^ 0x63

MA = [sum(xtime_power(x, n) << s for n, s in zip((23, 245, 48, 239), (24, 16, 8, 0))) for x in range(256)]
DA = [sum(xtime_power(x, n) << s for n, s in zip((16, 39, 6, 64), (24, 16, 8, 0))) for x in range(256)]
T0 = [((multiply(s, 3) << 24) | (s << 16) | (s << 8) | multiply(s, 2)) for s in map(aes_box, range(256))]
TT = [[((x << n) | (x >> ((32 - n) % 32))) & MASK for x in T0] for n in (0, 8, 16, 24)]

def signed(x):
    return x if x < 128 else x - 256

def units(text):
    data = text.encode('utf-16-le', errors='surrogatepass')
    return list(struct.unpack('<' + 'H' * (len(data) // 2), data))

class ReferenceSnow:
    def __init__(self, key):
        words = [((key[o] << 24) | (signed(key[o+1]) << 16) | (signed(key[o+2]) << 8) | signed(key[o+3])) & MASK for o in range(0, 16, 4)][::-1]
        self.s = [w ^ MASK for w in words] + words + [w ^ MASK for w in words] + words
        self.r1 = self.r2 = 0
        for _ in range(32):
            self.step(True)
        self.step()

    def step(self, initial=False):
        s = self.s
        f = ((s[15] + self.r1) & MASK) ^ self.r2
        new_r1 = (self.r2 + s[5]) & MASK
        self.r2 = TT[0][self.r1 & 255] ^ TT[1][(self.r1 >> 8) & 255] ^ TT[2][(self.r1 >> 16) & 255] ^ TT[3][self.r1 >> 24]
        self.r1 = new_r1
        v = ((s[0] << 8) & MASK) ^ MA[s[0] >> 24] ^ s[2] ^ (s[11] >> 8) ^ DA[s[11] & 255]
        word = f ^ s[0]
        self.s = s[1:] + [v ^ f if initial else v]
        return word

    def encode(self, data):
        assert len(data) % 4 == 0
        return b''.join(struct.pack('<I', (v + self.step()) & MASK) for v, in struct.iter_unpack('<I', data))

@dataclass
class Asset:
    name: str
    data: bytes
    flags: int = 7
    declared_size: int | None = None
    declared_md5: bytes | None = None
    chunk: int = 0
    digests: bytes = b''
    payload_override: bytes | None = None
    bad_checksum: bool = False
    page_override: int | None = None
    name_length_override: int | None = None
    digest_count_override: int | None = None

def align(n, block):
    return (n + block - 1) // block * block

def package_bytes(basename, assets, *, password='test-秘密-ß-password', version=3, first_byte=0xd2, count_override=None, bad_header=False):
    name = basename.lower()
    name_units = units(name)
    name_sum = sum(name_units)
    n = name_sum % 312 + 30
    rng = random.Random(0x5a22026)
    prefix = bytearray(rng.randbytes(n))
    prefix[0] = first_byte
    mask = [signed(b) >> 1 for b in prefix]
    pw = units(password)
    wire_units = [c ^ (mask[i % n] & 65535) for i, c in enumerate(pw)]
    raw_version = version ^ (mask[0] & 255)
    raw_length = len(pw) ^ (mask[0] & MASK)
    combined = name_units + pw
    hk = bytes((combined[i % len(combined)] + i) & 255 for i in range(16))
    ik = bytes(((2 + i % 3) * (combined[-1 - i % len(combined)] & 255) + i) & 255 for i in range(16))
    count = len(assets) if count_override is None else count_override
    checksum = (sum(wire_units) + raw_version + raw_length + count + int(bad_header)) & MASK
    prefix += bytes([raw_version]) + struct.pack('<I', raw_length) + struct.pack('<' + 'H' * len(wire_units), *wire_units)
    header_offset = len(prefix)
    prefix += ReferenceSnow(hk).encode(struct.pack('<II', checksum, count))
    prefix += bytes((name_sum * 3) % 212 + 33)
    index_offset = len(prefix)
    index = bytearray()
    payload = bytearray()
    metadata = []
    for number, a in enumerate(assets):
        if len(payload) % 1024:
            payload += bytes(align(len(payload), 1024) - len(payload))
        page = len(payload) // 1024
        md = a.declared_md5 if a.declared_md5 is not None else hashlib.md5(a.data).digest()
        clear = (zlib.compress(a.data) if a.flags & 1 and a.data else a.data) if a.payload_override is None else a.payload_override
        if a.flags & 6:
            clear += bytes(align(len(clear), 4) - len(clear))
        encoded = clear
        chars = units(a.name)
        key = bytes(((md[i] + 2 + i % 5) * (chars[i % len(chars)] & 255) + i) & 255 for i in range(16))
        if a.flags & 2:
            encoded = ReferenceSnow(key).encode(encoded)
        if a.flags & 4:
            encoded = ReferenceSnow(key).encode(encoded[:1024]) + encoded[1024:]
        size = len(a.data) if a.declared_size is None else a.declared_size
        actual_page = page if a.page_override is None else a.page_override
        dc = len(a.digests) // 16 if a.digest_count_override is None else a.digest_count_override
        extra = bytes(range(32)) if a.flags & 16 else b''
        cs = (a.flags + actual_page + size + len(encoded) + a.chunk + dc + sum(a.digests) + sum(md) + sum(extra) + a.bad_checksum) & MASK
        raw_name = a.name.encode('utf-16-le', errors='surrogatepass')
        index += struct.pack('<I', len(raw_name)//2 if a.name_length_override is None else a.name_length_override) + raw_name
        index += struct.pack('<7I', cs, a.flags, actual_page, size, len(encoded), a.chunk, dc) + a.digests + md + extra
        metadata.append(dict(index=number, name=a.name, page=actual_page, size=size, stored_size=len(encoded), md5=md.hex()))
        payload += encoded
    index_size = len(index)
    index += bytes(align(len(index), 4) - len(index))
    prefix += ReferenceSnow(ik).encode(index)
    prefix += bytes(align(len(prefix), 1024) - len(prefix))
    data_base = len(prefix)
    all_bytes = prefix + payload
    # Native archives use trailing 1 KiB file alignment, including zero-sized resources.
    all_bytes += bytes(align(len(all_bytes), 1024) - len(all_bytes))
    return bytes(all_bytes), dict(header_offset=header_offset, index_start=index_offset, index_bytes=index_size, data_base=data_base, entries=metadata)

