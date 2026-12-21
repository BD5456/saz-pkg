// SPDX-License-Identifier: MIT
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace SazPkg;

internal sealed record Entry(int Index, string Name, uint Flags, uint Page, uint Size, uint StoredSize,
    uint ChunkSize, uint DigestCount, byte[] Md5, byte[] Extra)
{
    internal long DataOffset { get; set; }
    internal bool Supported => (Flags & ~7U) == 0 && ChunkSize == 0 && DigestCount == 0;
    internal string Md5Hex => Convert.ToHexString(Md5).ToLowerInvariant();
}

internal sealed class Package : IDisposable
{
    private const int MaxEntries = 250_000;
    private const long MaxIndexBytes = 128L * 1024 * 1024;
    private static readonly Encoding Utf16 = new UnicodeEncoding(false, false, true);
    internal readonly string PathName;
    internal readonly FileStream File;
    internal readonly List<Entry> Entries = [];
    internal byte Version { get; private set; }
    internal bool Placeholder => File.Length == 0;
    internal long IndexStart { get; private set; }
    internal long IndexBytes { get; private set; }
    internal long DataBase { get; private set; }
    internal long TotalBytes => Entries.Sum(e => (long)e.Size);

    private Package(string path)
    {
        PathName = Path.GetFullPath(path);
        File = new FileStream(PathName, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.RandomAccess);
    }
    internal static Package Open(string path)
    {
        var p = new Package(path);
        try { p.Load(); return p; } catch { p.Dispose(); throw; }
    }
    private void Load()
    {
        if (Placeholder) return; // Distinguish empty placeholders from validated archives in every report.
        string name = Path.GetFileName(PathName).ToLowerInvariant();
        if (name.Length == 0 || name.Length > 255) throw new InvalidDataException("Invalid package basename.");
        ulong nameSum = 0;
        foreach (char c in name) nameSum += c;
        int n = (int)(nameSum % 312) + 30;
        byte[] prefix = new byte[n + 5]; File.ReadExactly(prefix);
        int mask0 = unchecked((sbyte)prefix[0]) >> 1;
        Version = (byte)(prefix[n] ^ (mask0 & 255));
        if (Version != 3) throw new NotSupportedException($"Unsupported package version {Version}; only version 3 is verified. Keep the original package filename.");
        uint rawLength = BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(n + 1));
        uint passwordLength = rawLength ^ unchecked((uint)mask0);
        if (passwordLength > 4096 || passwordLength * 2L > File.Length - File.Position)
            throw new InvalidDataException("Invalid password length (wrong filename or damaged header).");
        byte[] wirePassword = new byte[(int)passwordLength * 2]; File.ReadExactly(wirePassword);
        char[] password = new char[(int)passwordLength];
        uint expected = unchecked(rawLength + prefix[n]);
        for (int i = 0; i < password.Length; ++i)
        {
            ushort u = BinaryPrimitives.ReadUInt16LittleEndian(wirePassword.AsSpan(i * 2));
            expected = unchecked(expected + u);
            int mask = unchecked((sbyte)prefix[i % n]) >> 1;
            password[i] = (char)(u ^ (mask & 65535));
        }
        string combined = name + new string(password);
        byte[] header = new byte[8]; File.ReadExactly(header);
        new Snow(Snow.HeaderKey(combined)).Decrypt(header);
        uint checksum = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        if (checksum != unchecked(expected + count)) throw new InvalidDataException("Header checksum mismatch (wrong package basename or corrupt data).");
        IndexStart = File.Position + (long)((nameSum * 3) % 212) + 33;
        if (count > MaxEntries || IndexStart > File.Length || count > (File.Length - IndexStart) / 50)
            throw new InvalidDataException("Impossible entry count / index boundary.");
        File.Position = IndexStart;
        // Only complete encrypted words are readable. The consumed count, not read-ahead, locates the payload.
        long limit = Math.Min(MaxIndexBytes, File.Length - IndexStart) & ~3L;
        using var reader = new DecodedStream(File, limit, Snow.IndexKey(combined));
        var exactNames = new HashSet<string>(StringComparer.Ordinal);
        Span<byte> number = stackalloc byte[4];
        Span<byte> fields = stackalloc byte[28];
        for (int i = 0; i < count; ++i)
        {
            reader.ReadExactly(number);
            uint units = BinaryPrimitives.ReadUInt32LittleEndian(number);
            if (units == 0 || units > 32767) throw new InvalidDataException($"Invalid filename length at entry {i}.");
            byte[] encodedName = new byte[(int)units * 2]; reader.ReadExactly(encodedName);
            string originalName = Utf16.GetString(encodedName);
            if (!exactNames.Add(originalName)) throw new InvalidDataException($"Duplicate archive name at entry {i}.");
            reader.ReadExactly(fields);
            uint cs = BinaryPrimitives.ReadUInt32LittleEndian(fields);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(fields[4..]);
            uint page = BinaryPrimitives.ReadUInt32LittleEndian(fields[8..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(fields[12..]);
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(fields[16..]);
            uint chunk = BinaryPrimitives.ReadUInt32LittleEndian(fields[20..]);
            uint digests = BinaryPrimitives.ReadUInt32LittleEndian(fields[24..]);
            if (digests > 65536) throw new InvalidDataException($"Excessive digest count at entry {i}.");
            byte[] digestData = new byte[(int)digests * 16]; reader.ReadExactly(digestData);
            byte[] md5 = new byte[16]; reader.ReadExactly(md5);
            byte[] extra = new byte[(flags & 16) != 0 ? 32 : 0]; reader.ReadExactly(extra);
            uint entrySum = unchecked(flags + page + size + stored + chunk + digests);
            foreach (byte value in digestData) entrySum = unchecked(entrySum + value);
            foreach (byte value in md5) entrySum = unchecked(entrySum + value);
            foreach (byte value in extra) entrySum = unchecked(entrySum + value);
            if (entrySum != cs) throw new InvalidDataException($"Index checksum mismatch at entry {i}.");
            Entries.Add(new Entry(i, originalName, flags, page, size, stored, chunk, digests, md5, extra));
        }
        IndexBytes = reader.BytesConsumed;
        DataBase = Align(IndexStart + Align(IndexBytes, 4), 1024);
        if (DataBase > File.Length) throw new InvalidDataException("Payload base is past end of package.");
        foreach (Entry e in Entries)
        {
            e.DataOffset = DataBase + (long)e.Page * 1024;
            if (e.DataOffset > File.Length || e.StoredSize > File.Length - e.DataOffset)
                throw new InvalidDataException($"Payload range is outside package at entry {e.Index}.");
            if ((e.Flags & 6) != 0 && (e.StoredSize & 3) != 0)
                throw new InvalidDataException($"Encrypted payload is not word-aligned at entry {e.Index}.");
            if (e.Supported && (e.Flags & 1) == 0 && (e.StoredSize < e.Size || e.StoredSize - e.Size > 3))
                throw new InvalidDataException($"Uncompressed sizes disagree at entry {e.Index}.");
        }
        long end = DataBase;
        foreach (Entry e in Entries.Where(e => e.StoredSize != 0).OrderBy(e => e.DataOffset))
        {
            if (e.DataOffset < end) throw new InvalidDataException($"Overlapping payload at entry {e.Index}.");
            end = e.DataOffset + e.StoredSize;
        }
    }
    private static long Align(long n, int boundary) => checked((n + boundary - 1) / boundary * boundary);

    internal void Decode(Entry e, Stream output, long maxFileBytes, CancellationToken cancellation)
    {
        if (!e.Supported) throw new NotSupportedException($"Unsupported flags/chunk mode: flags=0x{e.Flags:x}, chunk={e.ChunkSize}, digests={e.DigestCount}. No output was committed.");
        if (e.Size > maxFileBytes) throw new InvalidDataException("Entry exceeds --max-file-mib.");
        // Verified native special case: empty resources have no zlib stream even when bit 0 is set.
        if (e.Size == 0 && e.StoredSize == 0)
        {
            if (!CryptographicOperations.FixedTimeEquals(MD5.HashData(ReadOnlySpan<byte>.Empty), e.Md5))
                throw new InvalidDataException("Empty-resource MD5 mismatch.");
            return;
        }
        File.Position = e.DataOffset;
        byte[] key = Snow.ContentKey(e.Name, e.Md5); // Preserve original index casing and separators!
        using var raw = new DecodedStream(File, e.StoredSize, (e.Flags & 2) != 0 ? key : null, (e.Flags & 4) != 0 ? key : null);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        byte[] buffer = new byte[64 * 1024];
        long written = 0;
        uint adlerA = 1, adlerB = 0;
        void Consume(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > e.Size - written) throw new InvalidDataException("Decompressed data exceeds its declared size.");
            md5.AppendData(bytes);
            if ((e.Flags & 1) != 0)
            {
                // Bounded sums avoid uint overflow even on large decompressed assets.
                for (int off = 0; off < bytes.Length; off += 5552)
                {
                    foreach (byte b in bytes.Slice(off, Math.Min(5552, bytes.Length - off))) { adlerA += b; adlerB += adlerA; }
                    adlerA %= 65521; adlerB %= 65521;
                }
            }
            output.Write(bytes); written += bytes.Length;
        }
        if ((e.Flags & 1) != 0)
        {
            using (var zlib = new ZLibStream(raw, CompressionMode.Decompress, leaveOpen: true))
            {
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int n = zlib.Read(buffer.AsSpan(0, (int)Math.Min(buffer.Length, (long)e.Size - written + 1)));
                    if (n == 0) break;
                    Consume(buffer.AsSpan(0, n));
                }
            }
            // Force all alignment bytes through the cipher and capture the actual wire trailer.
            while (raw.Read(buffer) != 0) cancellation.ThrowIfCancellationRequested();
            uint adler = (adlerB << 16) | adlerA;
            byte[] tail = raw.Tail;
            bool trailer = false;
            for (int padding = 0; padding <= 3; ++padding)
            {
                int pos = tail.Length - padding - 4;
                if (pos >= 0 && BinaryPrimitives.ReadUInt32BigEndian(tail.AsSpan(pos)) == adler) trailer = true;
            }
            if (!trailer) throw new InvalidDataException("Missing/corrupt zlib Adler-32 trailer (or excessive trailing bytes).");
        }
        else
        {
            while (written < e.Size)
            {
                cancellation.ThrowIfCancellationRequested();
                int n = raw.Read(buffer.AsSpan(0, (int)Math.Min(buffer.Length, e.Size - written)));
                if (n == 0) throw new EndOfStreamException("Truncated resource payload.");
                Consume(buffer.AsSpan(0, n));
            }
            while (raw.Read(buffer) != 0) cancellation.ThrowIfCancellationRequested(); // At most three alignment bytes.
        }
        if (written != e.Size) throw new InvalidDataException($"Resource size mismatch: expected {e.Size}, decoded {written}.");
        if (!CryptographicOperations.FixedTimeEquals(md5.GetHashAndReset(), e.Md5))
            throw new InvalidDataException("Resource MD5 mismatch. Refusing to commit the output.");
    }

    internal string Sha256()
    {
        File.Position = 0;
        return Convert.ToHexString(SHA256.HashData(File)).ToLowerInvariant();
    }
    public void Dispose() => File.Dispose();
}

