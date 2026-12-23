using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services.Files;

/// <summary>The bytes that came in aren't the ones that were announced. The part is sent again.</summary>
public sealed class PartMismatchException(string message) : Exception(message);

/// <summary>
/// Encrypts and stores files piece by piece, so a 99 MB file never sits in memory.
/// A file is cut into parts of 5 MB (one stored blob each, sent and repeated on their own) and each part into frames of 64 KB.
/// Every frame is sealed with AES-256-GCM under a key made for this one file from the workspace key. The file's id, the frame's
/// number and the file's full size are bound in, so frames can't be swapped, repeated, cut off or moved to another file.
/// Frame format: nonce (12) | tag (16) | ciphertext. Files from before this (PartBytes = 0) are one sealed blob.
/// </summary>
public sealed class FileVault(IFieldCipher cipher, IBlobStore blobs)
{
    public const int PartBytes = 5 * 1024 * 1024, Frame = 64 * 1024, Extra = 28;

    public static string Folder(Attachment a) => $"{a.WorkspaceId:N}/{a.Id:N}";
    private static string PartName(Attachment a, Guid blob) => $"{Folder(a)}/{blob:N}";
    public static string ThumbName(Attachment a) => $"{Folder(a)}/thumb";
    public static int PartsOf(long size) => (int)((size + PartBytes - 1) / PartBytes);
    public static long PartLength(Attachment a, int part) => Math.Min(a.PartBytes, a.Size - (long)part * a.PartBytes);

    private Task<byte[]> KeyAsync(Attachment a, CancellationToken ct) => cipher.FileKeyAsync(a.WorkspaceId, a.KeyId!.Value, a.Id, ct);

    /// <summary>Encrypts one part on its way to the store. Nothing is kept unless its length and SHA-256 are right.</summary>
    /// <returns>The name it got. A repeated part gets a new one, so a late request can never replace bytes that were already checked.</returns>
    public async Task<Guid> PutPartAsync(Attachment a, int part, Stream body, byte[] sha256, CancellationToken ct)
    {
        var name = Guid.NewGuid();
        await using var sealing = new SealingStream(body, await KeyAsync(a, ct), a.Id, a.Size, part * (a.PartBytes / Frame), PartLength(a, part), sha256);
        try { await blobs.PutAsync(PartName(a, name), sealing, ct); }
        catch when (sealing.Problem is { } p) { throw new PartMismatchException(p); }
        return name;
    }

    public Task DeletePartAsync(Attachment a, Guid blob, CancellationToken ct) => blobs.DeleteAsync(PartName(a, blob), ct);
    public Task DeleteAsync(Attachment a, CancellationToken ct) => blobs.DeleteAllAsync(Folder(a), ct);

    /// <summary>Decrypts bytes from (included) to end (not included) straight into a stream. False when the file isn't there any more.</summary>
    public async Task<bool> CopyToAsync(Attachment a, IReadOnlyList<FilePart> parts, Stream to, long from, long end, CancellationToken ct)
    {
        var key = await KeyAsync(a, ct);
        for (var p = (int)(from / a.PartBytes); from < end; p++)
        {
            long start = (long)p * a.PartBytes, length = PartLength(a, p), lo = from - start, hi = Math.Min(end - start, length);
            long first = lo / Frame, last = (hi - 1) / Frame;
            var at = first * (Frame + Extra);
            var row = parts.FirstOrDefault(x => x.Number == p);
            if (row is null) return false;
            await using var opening = new OpeningStream(to, key, a.Id, a.Size, p * (a.PartBytes / Frame) + (int)first, length - first * Frame, lo - first * Frame, hi - lo);
            if (!await blobs.CopyToAsync(PartName(a, row.Blob), opening, at, Math.Min((last + 1) * Frame, length) + (last + 1) * Extra - at, ct)) return false;
            if (!opening.Complete) throw new CryptographicException("A stored file is shorter than it should be.");
            from = start + hi;
        }
        return true;
    }

    /// <summary>A whole file as a stream that can seek, holding one window of it at a time. For the checks.</summary>
    public async Task<Stream?> OpenAsync(Attachment a, IReadOnlyList<FilePart> parts, CancellationToken ct)
    {
        if (a.PartBytes > 0) return parts.Count == PartsOf(a.Size) ? new StoredFileStream(this, a, parts, ct) : null;
        return await blobs.GetAsync(Folder(a), ct) is { } box ? new MemoryStream(await cipher.DecryptBytesAsync(a.WorkspaceId, box, ct), writable: false) : null;
    }

    /// <summary>Stores the same bytes again for another file. Every file has its own key, so they are opened and sealed anew, one part at a time.</summary>
    /// <returns>The parts of the copy, or null when the first file isn't there any more.</returns>
    public async Task<List<FilePart>?> CopyAsync(Attachment from, IReadOnlyList<FilePart> parts, Attachment to, CancellationToken ct)
    {
        try
        {
            if (from.PartBytes == 0)
            {
                if (await blobs.GetAsync(Folder(from), ct) is not { } box) return null;
                await blobs.PutAsync(Folder(to), new MemoryStream(box, writable: false), ct);
                return [];
            }
            await using var plain = await OpenAsync(from, parts, ct);
            if (plain is null) return null;
            var made = new List<FilePart>(); var room = new byte[from.PartBytes];
            for (var n = 0; n < PartsOf(from.Size); n++)
            {
                var piece = room.AsMemory(0, (int)PartLength(from, n));
                await plain.ReadExactlyAsync(piece, ct);
                made.Add(new FilePart { AttachmentId = to.Id, Number = n, WorkspaceId = to.WorkspaceId, Blob = await PutPartAsync(to, n, new MemoryStream(room, 0, piece.Length, writable: false), SHA256.HashData(piece.Span), ct) });
            }
            if (from.HasThumb && await GetThumbAsync(from, ct) is { } thumb) await PutThumbAsync(to, thumb, ct);
            return made;
        }
        catch { await DeleteAsync(to, CancellationToken.None); throw; }
    }

    public async Task PutThumbAsync(Attachment a, byte[] jpeg, CancellationToken ct) =>
        await blobs.PutAsync(ThumbName(a), new MemoryStream(await cipher.EncryptBytesAsync(a.WorkspaceId, jpeg, ct), writable: false), ct);
    public async Task<byte[]?> GetThumbAsync(Attachment a, CancellationToken ct) =>
        await blobs.GetAsync(ThumbName(a), ct) is { } box ? await cipher.DecryptBytesAsync(a.WorkspaceId, box, ct) : null;

    private static void Bind(Span<byte> aad, Guid file, int frame, long size)
    {
        file.TryWriteBytes(aad); BinaryPrimitives.WriteInt32BigEndian(aad[16..], frame); BinaryPrimitives.WriteInt64BigEndian(aad[20..], size);
    }

    /// <summary>Reads plain bytes from the request and gives sealed frames to the store.</summary>
    private sealed class SealingStream(Stream body, byte[] key, Guid file, long size, int frame, long left, byte[] sha256) : OneWayStream
    {
        private readonly AesGcm _gcm = new(key, 16);
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _box = ArrayPool<byte>.Shared.Rent(Frame + Extra);
        private int _at, _have; private bool _done;
        public string? Problem { get; private set; }
        public override bool CanRead => true;

        public override async ValueTask<int> ReadAsync(Memory<byte> to, CancellationToken ct = default)
        {
            if (_at == _have && !await NextAsync(ct)) return 0;
            var n = Math.Min(to.Length, _have - _at);
            _box.AsMemory(_at, n).CopyTo(to); _at += n;
            return n;
        }

        private async Task<bool> NextAsync(CancellationToken ct)
        {
            if (_done) return false;
            if (left == 0)
            {
                // Said before the store hears the end of the stream, so a wrong part is never stored.
                if (await body.ReadAsync(_box.AsMemory(0, 1), ct) > 0) throw Bad("That part is too long.");
                if (!CryptographicOperations.FixedTimeEquals(_hash.GetHashAndReset(), sha256)) throw Bad("That part arrived damaged. Please send it again.");
                _done = true;
                return false;
            }
            var n = (int)Math.Min(Frame, left);
            if (await body.ReadAtLeastAsync(_box.AsMemory(Extra, n), n, throwOnEndOfStream: false, ct) < n) throw Bad("That part is too short.");
            Seal(n);
            left -= n; _at = 0; _have = n + Extra;
            return true;
        }

        private void Seal(int n)
        {
            var data = _box.AsSpan(Extra, n);
            _hash.AppendData(data);
            Span<byte> aad = stackalloc byte[28]; Bind(aad, file, frame++, size);
            RandomNumberGenerator.Fill(_box.AsSpan(0, 12));
            _gcm.Encrypt(_box.AsSpan(0, 12), data, data, _box.AsSpan(12, 16), aad);
        }

        private InvalidDataException Bad(string why) { Problem = why; return new InvalidDataException(why); }
        private bool _gone;
        protected override void Dispose(bool disposing)
        {
            if (!_gone) { _gone = true; _gcm.Dispose(); _hash.Dispose(); ArrayPool<byte>.Shared.Return(_box, clearArray: true); }
            base.Dispose(disposing);
        }
    }

    /// <summary>Takes sealed frames from the store and passes on the plain bytes that were asked for. Only frames that open are passed on.</summary>
    /// <param name="left">Plain bytes from the first frame to the end of the part.</param>
    private sealed class OpeningStream(Stream to, byte[] key, Guid file, long size, int frame, long left, long skip, long take) : OneWayStream
    {
        private readonly AesGcm _gcm = new(key, 16);
        private readonly byte[] _box = ArrayPool<byte>.Shared.Rent(Frame + Extra);
        private int _have;
        public bool Complete => take == 0;
        public override bool CanWrite => true;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            while (data.Length > 0 && take > 0)
            {
                var full = (int)Math.Min(Frame, left) + Extra;
                var n = Math.Min(full - _have, data.Length);
                data[..n].CopyTo(_box.AsMemory(_have)); data = data[n..]; _have += n;
                if (_have < full) return;
                Open(full - Extra);
                var send = (int)Math.Min(full - Extra - skip, take);
                await to.WriteAsync(_box.AsMemory(Extra + (int)skip, send), ct);
                take -= send; skip = 0; left -= full - Extra; _have = 0;
            }
        }

        private void Open(int n)
        {
            Span<byte> aad = stackalloc byte[28]; Bind(aad, file, frame++, size);
            var data = _box.AsSpan(Extra, n);
            _gcm.Decrypt(_box.AsSpan(0, 12), data, _box.AsSpan(12, 16), data, aad);
        }

        private bool _gone;
        protected override void Dispose(bool disposing)
        {
            if (!_gone) { _gone = true; _gcm.Dispose(); ArrayPool<byte>.Shared.Return(_box, clearArray: true); }
            base.Dispose(disposing);
        }
    }

    private sealed class StoredFileStream(FileVault vault, Attachment a, IReadOnlyList<FilePart> parts, CancellationToken stop) : OneWayStream
    {
        private const int Window = 8 * Frame;
        private readonly byte[] _window = ArrayPool<byte>.Shared.Rent(Window);
        private long _from = -1; private int _have;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override long Length => a.Size;
        public override long Position { get; set; }
        public override long Seek(long offset, SeekOrigin origin)
        {
            var at = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };
            return at < 0 ? throw new IOException("Before the start of the file.") : Position = at;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> to, CancellationToken ct = default)
        {
            if (Position >= Length || to.Length == 0) return 0;
            if (_from < 0 || Position < _from || Position >= _from + _have)
            {
                var from = Position / Frame * Frame;
                var n = (int)Math.Min(Window, Length - from);
                _from = -1;
                if (!await vault.CopyToAsync(a, parts, new MemoryStream(_window, 0, n), from, from + n, ct.CanBeCanceled ? ct : stop)) throw new FileNotFoundException("The stored file is gone.");
                (_from, _have) = (from, n);
            }
            var at = (int)(Position - _from);
            var got = Math.Min(to.Length, _have - at);
            _window.AsMemory(at, got).CopyTo(to);
            Position += got;
            return got;
        }

        private bool _gone;
        protected override void Dispose(bool disposing)
        {
            if (!_gone) { _gone = true; ArrayPool<byte>.Shared.Return(_window, clearArray: true); }
            base.Dispose(disposing);
        }
    }

    /// <summary>The parts of Stream that nobody uses here.</summary>
    private abstract class OneWayStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

/// <summary>Checks the small preview the sender's browser made: a plain JPEG and nothing after it.</summary>
public static class Thumbs
{
    public const int MaxBytes = 200 * 1024;

    public static bool IsPlainJpeg(ReadOnlySpan<byte> b)
    {
        if (b.Length is < 100 or > MaxBytes || b[0] != 0xFF || b[1] != 0xD8 || b[^2] != 0xFF || b[^1] != 0xD9) return false;
        // Every block says how long it is, up to the picture data. A browser's own canvas writes no comments or app data beyond JFIF, EXIF and the colour profile.
        var at = 2;
        while (at + 4 <= b.Length)
        {
            if (b[at] != 0xFF) return false;
            var kind = b[at + 1];
            var n = BinaryPrimitives.ReadUInt16BigEndian(b[(at + 2)..]);
            if (n < 2 || at + 2 + n > b.Length) return false;
            if (kind is 0xC0 or 0xC2)
            {
                if (n < 8) return false;
                int h = BinaryPrimitives.ReadUInt16BigEndian(b[(at + 5)..]), w = BinaryPrimitives.ReadUInt16BigEndian(b[(at + 7)..]);
                if (w is 0 or > 1600 || h is 0 or > 1600) return false;
            }
            if (kind == 0xDA)
            {
                // Inside the picture data FF is followed by 00 or a restart mark; the first end mark has to be the last two bytes, unless more scans follow.
                for (at += 2 + n; at + 1 < b.Length; at++)
                    if (b[at] == 0xFF && b[at + 1] is not (0 or >= 0xD0 and <= 0xD7))
                    {
                        if (b[at + 1] == 0xD9) return at + 2 == b.Length;
                        break;
                    }
                continue;
            }
            if (kind is not (0xC0 or 0xC2 or 0xC4 or 0xDB or 0xDD or 0xE0 or 0xE1 or 0xE2)) return false;
            at += 2 + n;
        }
        return false;
    }
}
