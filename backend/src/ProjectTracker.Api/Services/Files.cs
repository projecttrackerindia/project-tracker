using Google;
using Google.Apis.Download;
using Google.Cloud.Storage.V1;

namespace ProjectTracker.Api.Services;

/// <summary>Where encrypted file bytes are kept. What is stored is already encrypted, so the store never sees a readable file.</summary>
public interface IBlobStore
{
    /// <summary>Stores what the stream gives. If the stream fails half way, nothing is stored under this name.</summary>
    Task PutAsync(string name, Stream data, CancellationToken ct = default);
    /// <summary>Writes part of a blob to a stream, a little at a time. False when there is no such blob.</summary>
    Task<bool> CopyToAsync(string name, Stream to, long from, long length, CancellationToken ct = default);
    /// <summary>All of a small blob.</summary>
    Task<byte[]?> GetAsync(string name, CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
    /// <summary>The blob with this name and everything under it ("name/…").</summary>
    Task DeleteAllAsync(string name, CancellationToken ct = default);
    /// <summary>Every file of one workspace: all names start with its id. Only for deleting a closed workspace.</summary>
    Task DeleteWorkspaceAsync(Guid workspaceId, CancellationToken ct = default);
}

/// <summary>Development and self-hosting: a private folder on disk.</summary>
public sealed class LocalBlobStore(IConfiguration config) : IBlobStore
{
    private const int Copy = 81920;
    private readonly string _root = Path.GetFullPath(config["Files:LocalPath"] ?? Path.Combine(Path.GetTempPath(), "project-tracker-files"));

    private string PathOf(string name) => Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar));

    public async Task PutAsync(string name, Stream data, CancellationToken ct = default)
    {
        string path = PathOf(name), half = path + ".half";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await using (var f = new FileStream(half, FileMode.Create, FileAccess.Write, FileShare.None, 0, useAsync: true)) await data.CopyToAsync(f, Copy, ct);
            File.Move(half, path, overwrite: true);
        }
        catch { File.Delete(half); throw; }
    }

    public async Task<bool> CopyToAsync(string name, Stream to, long from, long length, CancellationToken ct = default)
    {
        if (!File.Exists(PathOf(name))) return false;
        await using var f = new FileStream(PathOf(name), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 0, useAsync: true);
        f.Position = from;
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(Copy);
        try
        {
            while (length > 0)
            {
                var n = await f.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length)), ct);
                if (n == 0) break;
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
                length -= n;
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        return true;
    }

    public async Task<byte[]?> GetAsync(string name, CancellationToken ct = default) =>
        File.Exists(PathOf(name)) ? await File.ReadAllBytesAsync(PathOf(name), ct) : null;

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        if (File.Exists(PathOf(name))) File.Delete(PathOf(name));
        return Task.CompletedTask;
    }

    public Task DeleteAllAsync(string name, CancellationToken ct = default)
    {
        if (Directory.Exists(PathOf(name))) Directory.Delete(PathOf(name), recursive: true);
        return DeleteAsync(name, ct);
    }

    public Task DeleteWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("No workspace.", nameof(workspaceId));
        if (Directory.Exists(PathOf(workspaceId.ToString("N")))) Directory.Delete(PathOf(workspaceId.ToString("N")), recursive: true);
        return Task.CompletedTask;
    }
}

/// <summary>Production: a private Cloud Storage bucket in India (see infra/terraform/storage.tf).</summary>
public sealed class GcsBlobStore(IConfiguration config) : IBlobStore
{
    private readonly string _bucket = config["Files:GcsBucket"] ?? throw new InvalidOperationException("Files:GcsBucket is not set.");
    private readonly Lazy<StorageClient> _client = new(StorageClient.Create);
    private static bool Missing(GoogleApiException e) => e.HttpStatusCode == System.Net.HttpStatusCode.NotFound;

    // The library keeps one chunk in memory for each upload, 10 MB unless told otherwise.
    public Task PutAsync(string name, Stream data, CancellationToken ct = default) =>
        _client.Value.UploadObjectAsync(_bucket, name, "application/octet-stream", data, new UploadObjectOptions { ChunkSize = 1024 * 1024 }, ct);

    public async Task<bool> CopyToAsync(string name, Stream to, long from, long length, CancellationToken ct = default)
    {
        var options = new DownloadObjectOptions
        {
            Range = new System.Net.Http.Headers.RangeHeaderValue(from, from + length - 1),
            DownloadValidationMode = DownloadValidationMode.Never, // its checksum is of the whole object; ours is in every frame
        };
        try { await _client.Value.DownloadObjectAsync(_bucket, name, to, options, ct); return true; }
        catch (GoogleApiException e) when (Missing(e)) { return false; }
    }

    public async Task<byte[]?> GetAsync(string name, CancellationToken ct = default)
    {
        using var stream = new MemoryStream();
        try { await _client.Value.DownloadObjectAsync(_bucket, name, stream, cancellationToken: ct); }
        catch (GoogleApiException e) when (Missing(e)) { return null; }
        return stream.ToArray();
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        try { await _client.Value.DeleteObjectAsync(_bucket, name, cancellationToken: ct); }
        catch (GoogleApiException e) when (Missing(e)) { /* already gone */ }
    }

    public async Task DeleteAllAsync(string name, CancellationToken ct = default)
    {
        await foreach (var o in _client.Value.ListObjectsAsync(_bucket, name + "/").WithCancellation(ct)) await DeleteAsync(o.Name, ct);
        await DeleteAsync(name, ct);
    }

    public async Task DeleteWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("No workspace.", nameof(workspaceId));
        await foreach (var o in _client.Value.ListObjectsAsync(_bucket, $"{workspaceId:N}/").WithCancellation(ct)) await DeleteAsync(o.Name, ct);
    }
}
