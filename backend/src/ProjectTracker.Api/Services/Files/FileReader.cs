using System.Buffers.Binary;
using System.Text;

namespace ProjectTracker.Api.Services.Files;

/// <summary>Reads pieces of a file by position. Asking beyond the end gives fewer bytes, never an error.</summary>
internal sealed class FileReader(Stream stream, long size)
{
    public long Size { get; } = size;

    public async Task<byte[]> AtAsync(long at, int count, CancellationToken ct)
    {
        if (at < 0 || at >= Size || count <= 0) return [];
        var b = new byte[Math.Min(count, Size - at)];
        stream.Position = at;
        var n = await stream.ReadAtLeastAsync(b, b.Length, throwOnEndOfStream: false, ct);
        return n == b.Length ? b : b[..n];
    }

    /// <summary>The whole file in overlapping windows, so nothing is missed at a seam.</summary>
    public async IAsyncEnumerable<(long At, byte[] Bytes)> WindowsAsync(int window, int overlap, long upTo, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        for (long at = 0; at < Math.Min(Size, upTo); at += window - overlap)
        {
            var b = await AtAsync(at, window, ct);
            yield return (at, b);
            if (b.Length < window) yield break;
        }
    }

    public Stream Slice(long at, long length) => new SliceStream(this, at, Math.Max(0, Math.Min(length, Size - at)));

    private sealed class SliceStream(FileReader file, long at, long left) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> to, CancellationToken ct = default)
        {
            var b = await file.AtAsync(at, (int)Math.Min(to.Length, left), ct);
            b.CopyTo(to); at += b.Length; left -= b.Length;
            return b.Length;
        }
        public override Task<int> ReadAsync(byte[] b, int o, int n, CancellationToken ct) => ReadAsync(b.AsMemory(o, n), ct).AsTask();
        public override int Read(byte[] b, int o, int n) => ReadAsync(b.AsMemory(o, n)).AsTask().GetAwaiter().GetResult();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }
}

/// <param name="Name2">The name written a second time in front of the data. An honest archive has the same one.</param>
internal sealed record Entry(string Name, long Packed, long Size, bool Locked, int Method, long At, bool Folder = false)
{
    public string Name2 { get; set; } = "";
}

/// <param name="Whole">False when some entries could not be listed.</param>
/// <param name="HeadersLocked">Even the names are behind the password.</param>
internal sealed record Listing(List<Entry> Entries, bool Whole, bool HeadersLocked = false, bool Overlaps = false);

/// <summary>Lists what is in an archive from its headers. Nothing is unpacked, and every loop has an end.</summary>
internal static class Archives
{
    public const int MaxEntries = 50_000;
    private static ushort U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    private static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
    private static ulong U64(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);
    private static long Cap(ulong v) => v > long.MaxValue / 4 ? long.MaxValue / 4 : (long)v;

    /// <summary>Finds a zip's list at the end of any file, also one glued behind a picture. Null when there is none.</summary>
    public static async Task<Listing?> ZipAsync(FileReader f, CancellationToken ct)
    {
        var tailAt = Math.Max(0, f.Size - 65_557);
        var tail = await f.AtAsync(tailAt, 65_557, ct);
        for (var i = tail.Length - 22; i >= 0; i--)
        {
            if (tail[i] != 'P' || U32(tail, i) != 0x06054b50) continue;
            long count = U16(tail, i + 10), length = U32(tail, i + 12), at = U32(tail, i + 16), end = tailAt + i;
            if (i >= 20 && U32(tail, i - 20) == 0x07064b50) // more than 4 GB or 65,535 entries is written elsewhere
            {
                var big = await f.AtAsync(Cap(U64(tail, i - 20 + 8)), 56, ct);
                if (big.Length == 56 && U32(big, 0) == 0x06064b50) (count, length, at) = (Cap(U64(big, 32)), Cap(U64(big, 40)), Cap(U64(big, 48)));
            }
            if (length > f.Size || at > f.Size) continue;
            // A zip glued behind something else still counts its positions from its own start.
            var shift = 0L;
            if (await StartsAsync(f, at, 0x02014b50, ct) is false && count > 0)
            {
                shift = end - length - at;
                if (shift < 0 || !await StartsAsync(f, at + shift, 0x02014b50, ct)) continue;
            }
            return await ZipListAsync(f, at + shift, length, count, shift, ct);
        }
        return null;
    }

    private static async Task<bool> StartsAsync(FileReader f, long at, uint mark, CancellationToken ct) => await f.AtAsync(at, 4, ct) is { Length: 4 } b && U32(b, 0) == mark;

    private static async Task<Listing> ZipListAsync(FileReader f, long at, long length, long count, long shift, CancellationToken ct)
    {
        var all = new List<Entry>(); var end = Math.Min(f.Size, at + length);
        var b = Array.Empty<byte>(); var p = 0; long from = at;
        while (all.Count < MaxEntries && from + p < end)
        {
            if (b.Length - p < 46 + 3 * 65_535 && from + b.Length < end) { from += p; p = 0; b = await f.AtAsync(from, (int)Math.Min(1 << 20, end - from), ct); }
            if (b.Length - p < 46 || U32(b, p) != 0x02014b50) break;
            int flags = U16(b, p + 8), method = U16(b, p + 10), n = U16(b, p + 28), x = U16(b, p + 30), c = U16(b, p + 32);
            ulong packed = U32(b, p + 20), size = U32(b, p + 24), local = U32(b, p + 42);
            if (p + 46 + n + x + c > b.Length) break;
            for (var e = p + 46 + n; e + 4 <= p + 46 + n + x; e += 4 + U16(b, e + 2))
            {
                if (U16(b, e) != 1) continue; // 64-bit sizes, only those that didn't fit
                var v = e + 4; var stop = Math.Min(v + U16(b, e + 2), p + 46 + n + x);
                if (size == uint.MaxValue && v + 8 <= stop) { size = U64(b, v); v += 8; }
                if (packed == uint.MaxValue && v + 8 <= stop) { packed = U64(b, v); v += 8; }
                if (local == uint.MaxValue && v + 8 <= stop) local = U64(b, v);
            }
            var name = Encoding.UTF8.GetString(b, p + 46, n);
            all.Add(new(name, Cap(packed), Cap(size), (flags & 1) != 0, method, Cap(local) + shift, name.EndsWith('/')));
            p += 46 + n + x + c;
        }
        // Entries that share the same data are how a tiny file becomes a huge one.
        var data = all.Where(e => e.Packed > 0).OrderBy(e => e.At).ToList();
        var overlaps = data.Zip(data.Skip(1)).Any(z => z.First.At + 30 + z.First.Packed > z.Second.At);
        return new(all, all.Count == count, Overlaps: overlaps);
    }

    /// <summary>Where an entry's data starts, and the name written there.</summary>
    public static async Task<(long At, string Name)?> LocalAsync(FileReader f, Entry e, CancellationToken ct)
    {
        var b = await f.AtAsync(e.At, 30 + 1024, ct);
        if (b.Length < 30 || U32(b, 0) != 0x04034b50) return null;
        int n = U16(b, 26), x = U16(b, 28);
        return (e.At + 30 + n + x, Encoding.UTF8.GetString(b, 30, Math.Min(n, b.Length - 30)));
    }

    public static async Task<Listing> RarAsync(FileReader f, CancellationToken ct)
    {
        var all = new List<Entry>();
        var sign = await f.AtAsync(0, 8, ct);
        if (sign.Length < 8) return new(all, false);
        var v5 = sign[6] == 1; long at = v5 ? 8 : 7;
        while (all.Count < MaxEntries && at < f.Size)
        {
            var b = await f.AtAsync(at, 70_000, ct);
            if (v5)
            {
                var p = 4; ulong extra = 0, data = 0;
                if (!V(b, ref p, out var size) || size is 0 or > 2_097_152) return new(all, false);
                var start = p;
                if (!V(b, ref p, out var type) || !V(b, ref p, out var flags) || ((flags & 1) != 0 && !V(b, ref p, out extra)) || ((flags & 2) != 0 && !V(b, ref p, out data))) return new(all, false);
                if (type == 4) return new(all, false, HeadersLocked: true);
                if (type == 5) return new(all, true);
                if (type == 2)
                {
                    if (!V(b, ref p, out var ff) || !V(b, ref p, out var full) || !V(b, ref p, out _)) return new(all, false);
                    p += ((ff & 2) != 0 ? 4 : 0) + ((ff & 4) != 0 ? 4 : 0);
                    if (!V(b, ref p, out _) || !V(b, ref p, out _) || !V(b, ref p, out var n) || n > 65_535 || p + (int)n > b.Length) return new(all, false);
                    var name = Encoding.UTF8.GetString(b, p, (int)n);
                    var locked = false; var x = start + (long)size - Cap(extra);
                    if (extra > 0 && x >= p && x < b.Length)
                        for (var q = (int)x; V(b, ref q, out var rs) && rs > 0 && rs < 65_536;) { var next = q + (int)rs; if (V(b, ref q, out var rt) && rt == 1) locked = true; q = next; if (q >= start + (long)size) break; }
                    all.Add(new(name, Cap(data), Cap(full), locked, -1, at, (ff & 1) != 0));
                }
                at += start + (long)size + Cap(data);
            }
            else
            {
                if (b.Length < 7) break;
                int type = b[2], flags = U16(b, 3), size = U16(b, 5);
                if (size < 7) return new(all, false);
                long data = (flags & 0x8000) != 0 && b.Length >= 11 ? U32(b, 7) : 0;
                if (type == 0x73 && (flags & 0x80) != 0) return new(all, false, HeadersLocked: true);
                if (type == 0x7b) return new(all, true);
                if (type == 0x74 && b.Length >= 32)
                {
                    int n = U16(b, 26), p = 32 + ((flags & 0x100) != 0 ? 8 : 0);
                    if (p + n > b.Length) return new(all, false);
                    var raw = b.AsSpan(p, n); if (raw.IndexOf((byte)0) is >= 0 and var z) raw = raw[..z];
                    data = U32(b, 7);
                    all.Add(new(Encoding.UTF8.GetString(raw), data, U32(b, 11), (flags & 4) != 0, -1, at, (flags & 0xe0) == 0xe0));
                }
                at += size + data;
            }
        }
        return new(all, at >= f.Size);
    }

    private static bool V(byte[] b, ref int p, out ulong v)
    {
        v = 0;
        for (var s = 0; s < 63 && p >= 0 && p < b.Length; s += 7) { var x = b[p++]; v |= (ulong)(x & 0x7f) << s; if ((x & 0x80) == 0) return true; }
        return false;
    }

    /// <summary>Names inside an old Office file (doc, xls, ppt, msi): it is a small file system of its own.</summary>
    public static async Task<(HashSet<string> Names, bool Installer, bool Whole)> OleAsync(FileReader f, CancellationToken ct)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var installer = false;
        var h = await f.AtAsync(0, 512, ct);
        if (h.Length < 512 || U16(h, 30) is not (9 or 12)) return (names, false, false);
        int shift = U16(h, 30), sector = 1 << shift, per = sector / 4; long dir = U32(h, 48);
        for (var turn = 0; turn < 4096; turn++)
        {
            if (dir >= 0xFFFFFFFA) return (names, installer, true);
            var s = await f.AtAsync((dir + 1) << shift, sector, ct);
            if (s.Length < sector) break;
            for (var i = 0; i + 128 <= sector; i += 128)
            {
                var n = U16(s, i + 64);
                if (s[i + 66] == 0 || n is < 2 or > 64) continue;
                names.Add(Encoding.Unicode.GetString(s, i, n - 2));
                if (s[i + 66] == 5 && Convert.ToHexString(s, i + 80, 16) is "84100C0000000000C000000000000046" or "86100C0000000000C000000000000046") installer = true;
            }
            var page = dir / per; // which part of the table has the next number; beyond 109 parts the file is over 6 MB and the chain is followed further
            if (page >= 109)
            {
                long more = U32(h, 68); var skip = (page - 109) / (per - 1);
                byte[] d = [];
                for (var k = 0; k <= skip && k < 1024; k++) { d = await f.AtAsync((more + 1) << shift, sector, ct); if (d.Length < sector) return (names, installer, false); more = U32(d, sector - 4); }
                if (d.Length < sector) return (names, installer, false);
                page = U32(d, (int)((page - 109) % (per - 1)) * 4);
            }
            else page = U32(h, 76 + (int)page * 4);
            var t = await f.AtAsync(((page + 1) << shift) + dir % per * 4, 4, ct);
            if (t.Length < 4) break;
            dir = U32(t, 0);
        }
        return (names, installer, false);
    }

    /// <summary>One 512-byte tar header.</summary>
    public static (string Name, long Size, char Type)? Tar(ReadOnlySpan<byte> b)
    {
        if (b.Length < 512 || !b.Slice(257, 5).SequenceEqual("ustar"u8)) return null;
        static string Text(ReadOnlySpan<byte> s) => Encoding.UTF8.GetString(s.IndexOf((byte)0) is >= 0 and var z ? s[..z] : s);
        long size = 0;
        if ((b[124] & 0x80) != 0) foreach (var c in b.Slice(128, 8)) size = size << 8 | c;
        else foreach (var c in b.Slice(124, 12)) if (c is >= (byte)'0' and <= (byte)'7') size = size * 8 + c - '0';
        return (Text(b[..100]), size < 0 ? long.MaxValue / 4 : Math.Min(size, long.MaxValue / 4), (char)b[156]);
    }
}
