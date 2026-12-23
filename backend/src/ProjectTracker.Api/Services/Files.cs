using Google;
using Google.Cloud.Storage.V1;

namespace ProjectTracker.Api.Services;

/// <summary>Where encrypted file bytes are kept. What is stored is already encrypted, so the store never sees a readable file.</summary>
public interface IBlobStore
{
    Task PutAsync(string name, byte[] data, CancellationToken ct = default);
    Task<byte[]?> GetAsync(string name, CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
    /// <summary>Every file of one workspace: all names start with its id. Only for deleting a closed workspace.</summary>
    Task DeleteWorkspaceAsync(Guid workspaceId, CancellationToken ct = default);
}

/// <summary>Development and self-hosting: a private folder on disk.</summary>
public sealed class LocalBlobStore(IConfiguration config) : IBlobStore
{
    private readonly string _root = Path.GetFullPath(config["Files:LocalPath"] ?? Path.Combine(Path.GetTempPath(), "project-tracker-files"));

    private string PathOf(string name) => Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar));

    public async Task PutAsync(string name, byte[] data, CancellationToken ct = default)
    {
        var path = PathOf(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, data, ct);
    }

    public async Task<byte[]?> GetAsync(string name, CancellationToken ct = default) =>
        File.Exists(PathOf(name)) ? await File.ReadAllBytesAsync(PathOf(name), ct) : null;

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        if (File.Exists(PathOf(name))) File.Delete(PathOf(name));
        return Task.CompletedTask;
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

    public async Task PutAsync(string name, byte[] data, CancellationToken ct = default)
    {
        using var stream = new MemoryStream(data, writable: false);
        await _client.Value.UploadObjectAsync(_bucket, name, "application/octet-stream", stream, cancellationToken: ct);
    }

    public async Task<byte[]?> GetAsync(string name, CancellationToken ct = default)
    {
        using var stream = new MemoryStream();
        try { await _client.Value.DownloadObjectAsync(_bucket, name, stream, cancellationToken: ct); }
        catch (GoogleApiException e) when (e.HttpStatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
        return stream.ToArray();
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        try { await _client.Value.DeleteObjectAsync(_bucket, name, cancellationToken: ct); }
        catch (GoogleApiException e) when (e.HttpStatusCode == System.Net.HttpStatusCode.NotFound) { /* already gone */ }
    }

    public async Task DeleteWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("No workspace.", nameof(workspaceId));
        await foreach (var o in _client.Value.ListObjectsAsync(_bucket, $"{workspaceId:N}/").WithCancellation(ct)) await DeleteAsync(o.Name, ct);
    }
}
