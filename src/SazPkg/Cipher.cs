// SPDX-License-Identifier: MIT
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace SazPkg;

/// <summary>The package's SNOW-derived cipher, not standard SNOW wire encryption.
/// Native signed-char key loading and additive little-endian encryption are intentional.</summary>
internal sealed class Snow
{
    private const uint Mask = uint.MaxValue;
    private static readonly uint[] Mul = new uint[256], Div = new uint[256];
    private static readonly uint[] T0 = new uint[256], T1 = new uint[256], T2 = new uint[256], T3 = new uint[256];
    private readonly uint[] state = new uint[16];
    private uint r1, r2;
    private int head;

    static Snow()
    {
        unchecked
        {
            for (int i = 0; i < 256; ++i)
            {
                Mul[i] = (PowX(i, 23) << 24) | (PowX(i, 245) << 16) | (PowX(i, 48) << 8) | PowX(i, 239);
                Div[i] = (PowX(i, 16) << 24) | (PowX(i, 39) << 16) | (PowX(i, 6) << 8) | PowX(i, 64);
                int inv = i == 0 ? 0 : GfPow(i, 254);
                int box = inv ^ Rot8(inv, 1) ^ Rot8(inv, 2) ^ Rot8(inv, 3) ^ Rot8(inv, 4) ^ 0x63;
                uint x = (uint)((GfMul(box, 3) << 24) | (box << 16) | (box << 8) | GfMul(box, 2));
                T0[i] = x; T1[i] = (x << 8) | (x >> 24);
                T2[i] = (x << 16) | (x >> 16); T3[i] = (x << 24) | (x >> 8);
            }
        }
    }

    private static uint PowX(int a, int exponent)
    {
        for (int i = 0; i < exponent; ++i) a = ((a << 1) ^ ((a & 128) != 0 ? 0xa9 : 0)) & 255;
        return (uint)a;
    }
    private static int GfMul(int a, int b)
    {
        int result = 0;
        while (b != 0)
        {
            if ((b & 1) != 0) result ^= a;
            a = ((a << 1) ^ ((a & 128) != 0 ? 0x1b : 0)) & 255;
            b >>= 1;
        }
        return result;
    }
    private static int GfPow(int value, int n)
    {
        int result = 1;
        while (n != 0) { if ((n & 1) != 0) result = GfMul(result, value); value = GfMul(value, value); n >>= 1; }
        return result;
    }
    private static int Rot8(int a, int n) => ((a << n) | (a >> (8 - n))) & 255;

    private static uint Sign(byte b) => unchecked((uint)(int)(sbyte)b);

    internal Snow(ReadOnlySpan<byte> key)
    {
        if (key.Length != 16) throw new ArgumentException("A 16-byte package key is required.");
        unchecked
        {
            for (int i = 0; i < 4; ++i)
            {
                int o = (3 - i) * 4;
                uint word = ((uint)key[o] << 24) | (Sign(key[o + 1]) << 16) | (Sign(key[o + 2]) << 8) | Sign(key[o + 3]);
                state[i] = word ^ Mask; state[4 + i] = word;
                state[8 + i] = word ^ Mask; state[12 + i] = word;
            }
        }
        for (int i = 0; i < 32; ++i) Clock(true);
        Clock(false); // The native generator drops one normal clock after initialization.
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal uint Clock(bool initialize = false)
    {
        unchecked
        {
            int h = head;
            uint s0 = state[h], oldR1 = r1;
            uint f = (state[(h + 15) & 15] + oldR1) ^ r2;
            r1 = r2 + state[(h + 5) & 15];
            r2 = T0[(byte)oldR1] ^ T1[(byte)(oldR1 >> 8)] ^ T2[(byte)(oldR1 >> 16)] ^ T3[oldR1 >> 24];
            uint s11 = state[(h + 11) & 15];
            uint v = (s0 << 8) ^ Mul[s0 >> 24] ^ state[(h + 2) & 15] ^ (s11 >> 8) ^ Div[(byte)s11];
            state[h] = initialize ? v ^ f : v;
            head = (h + 1) & 15;
            return f ^ s0;
        }
    }

    internal void Decrypt(Span<byte> bytes)
    {
        if ((bytes.Length & 3) != 0) throw new InvalidDataException("Encrypted data is not word-aligned.");
        for (int i = 0; i < bytes.Length; i += 4)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[i..], unchecked(BinaryPrimitives.ReadUInt32LittleEndian(bytes[i..]) - Clock()));
    }

    internal static byte[] HeaderKey(string combined)
        => Enumerable.Range(0, 16).Select(i => unchecked((byte)((byte)combined[i % combined.Length] + i))).ToArray();
    internal static byte[] IndexKey(string combined)
        => Enumerable.Range(0, 16).Select(i => unchecked((byte)((2 + i % 3) * (byte)combined[combined.Length - 1 - i % combined.Length] + i))).ToArray();
    internal static byte[] ContentKey(string originalName, ReadOnlySpan<byte> md5)
    {
        byte[] key = new byte[16];
        for (int i = 0; i < key.Length; ++i)
            key[i] = unchecked((byte)((md5[i] + 2 + i % 5) * (byte)originalName[i % originalName.Length] + i));
        return key;
    }
}

/// <summary>Bounded, buffered reads with 32-bit transforms. Partial caller reads never lose word bytes.</summary>
internal sealed class DecodedStream : Stream
{
    private readonly Stream source;
    private readonly Snow? full, prefix;
    private readonly byte[] buffer = new byte[64 * 1024];
    private readonly byte[] tail = new byte[7];
    private readonly long length;
    private long loaded, consumed;
    private int offset, available;
    internal long BytesConsumed => consumed;
    internal long BytesLoaded => loaded;
    internal byte[] Tail => tail.AsSpan(0, (int)Math.Min(loaded, tail.Length)).ToArray();

    internal DecodedStream(Stream source, long length, byte[]? fullKey, byte[]? prefixKey = null)
    {
        this.source = source; this.length = length;
        full = fullKey is null ? null : new Snow(fullKey);
        prefix = prefixKey is null ? null : new Snow(prefixKey);
        if (length < 0 || ((full is not null || prefix is not null) && (length & 3) != 0))
            throw new InvalidDataException("Encrypted stream length must be a multiple of four.");
    }
    public override int Read(Span<byte> destination)
    {
        if (destination.Length == 0) return 0;
        if (available == 0)
        {
            int n = (int)Math.Min(buffer.Length, length - loaded);
            if (n == 0) return 0;
            source.ReadExactly(buffer.AsSpan(0, n));
            if (prefix is not null && loaded < 1024)
                prefix.Decrypt(buffer.AsSpan(0, (int)Math.Min(n, 1024 - loaded)));
            full?.Decrypt(buffer.AsSpan(0, n));
            int oldCount = (int)Math.Min(loaded, tail.Length);
            if (n >= tail.Length) buffer.AsSpan(n - tail.Length, tail.Length).CopyTo(tail);
            else
            {
                int keep = Math.Min(oldCount, tail.Length - n);
                tail.AsSpan(oldCount - keep, keep).CopyTo(tail);
                buffer.AsSpan(0, n).CopyTo(tail.AsSpan(keep));
            }
            loaded += n; offset = 0; available = n;
        }
        int take = Math.Min(destination.Length, available);
        buffer.AsSpan(offset, take).CopyTo(destination);
        offset += take; available -= take; consumed += take;
        return take;
    }
    public override int Read(byte[] array, int offset, int count) => Read(array.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => consumed; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    // The package owns the source stream; disposing this wrapper never closes the package.
}

