using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Google.Cloud.Kms.V1;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Security;

/// <summary>
/// Wraps (encrypts) a workspace data key with the key-encryption key.
/// Everything here is symmetric AES-256, which stays secure against quantum computers
/// (Grover's algorithm only halves the effective strength, to 128 bits).
/// </summary>
public interface IKeyWrapper
{
    string KekName { get; }
    Task<byte[]> WrapAsync(byte[] dataKey, byte[] associatedData, CancellationToken ct = default);
    Task<byte[]> UnwrapAsync(byte[] wrapped, byte[] associatedData, CancellationToken ct = default);
}

/// <summary>Development and self-hosting: the master key comes from configuration or a secret manager.</summary>
public sealed class LocalKeyWrapper : IKeyWrapper
{
    private readonly byte[] _master;
    public string KekName => "local:v1";

    public LocalKeyWrapper(IConfiguration config)
    {
        var b64 = config["Encryption:LocalMasterKey"];
        if (string.IsNullOrWhiteSpace(b64))
            throw new InvalidOperationException("Encryption:LocalMasterKey is not set (32 random bytes, base64).");
        _master = Convert.FromBase64String(b64);
        if (_master.Length != 32) throw new InvalidOperationException("Encryption:LocalMasterKey must be 32 bytes.");
    }

    public Task<byte[]> WrapAsync(byte[] dataKey, byte[] aad, CancellationToken ct = default) =>
        Task.FromResult(AesGcmBox.Seal(_master, dataKey, aad));

    public Task<byte[]> UnwrapAsync(byte[] wrapped, byte[] aad, CancellationToken ct = default) =>
        Task.FromResult(AesGcmBox.Open(_master, wrapped, aad));
}

/// <summary>
/// Production: the key-encryption key lives in Google Cloud KMS (an AES-256 key, ideally HSM-backed)
/// and never leaves it. Calls to KMS travel over Google's post-quantum (ML-KEM) protected API endpoints.
/// </summary>
public sealed class GcpKmsKeyWrapper(IConfiguration config) : IKeyWrapper
{
    private readonly string _keyName = config["Encryption:GcpKmsKeyName"]
        ?? throw new InvalidOperationException("Encryption:GcpKmsKeyName is not set.");
    private readonly Lazy<KeyManagementServiceClient> _client = new(KeyManagementServiceClient.Create);

    public string KekName => "gcpkms:" + _keyName;

    public async Task<byte[]> WrapAsync(byte[] dataKey, byte[] aad, CancellationToken ct = default)
    {
        var res = await _client.Value.EncryptAsync(new EncryptRequest
        {
            Name = _keyName,
            Plaintext = ByteString.CopyFrom(dataKey),
            AdditionalAuthenticatedData = ByteString.CopyFrom(aad),
        }, ct);
        return res.Ciphertext.ToByteArray();
    }

    public async Task<byte[]> UnwrapAsync(byte[] wrapped, byte[] aad, CancellationToken ct = default)
    {
        // The key version is recorded inside the ciphertext, so decrypt uses the crypto-key name.
        var res = await _client.Value.DecryptAsync(new DecryptRequest
        {
            Name = _keyName,
            Ciphertext = ByteString.CopyFrom(wrapped),
            AdditionalAuthenticatedData = ByteString.CopyFrom(aad),
        }, ct);
        return res.Plaintext.ToByteArray();
    }
}

/// <summary>AES-256-GCM: nonce(12) | tag(16) | ciphertext.</summary>
public static class AesGcmBox
{
    public static byte[] Seal(byte[] key, byte[] plaintext, byte[] aad)
    {
        var output = new byte[12 + 16 + plaintext.Length];
        var nonce = output.AsSpan(0, 12);
        RandomNumberGenerator.Fill(nonce);
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(nonce, plaintext, output.AsSpan(28), output.AsSpan(12, 16), aad);
        return output;
    }

    public static byte[] Open(byte[] key, byte[] box, byte[] aad)
    {
        if (box.Length < 28) throw new CryptographicException("Ciphertext too short.");
        var plaintext = new byte[box.Length - 28];
        using var gcm = new AesGcm(key, 16);
        gcm.Decrypt(box.AsSpan(0, 12), box.AsSpan(28), box.AsSpan(12, 16), plaintext, aad);
        return plaintext;
    }
}

/// <summary>
/// Envelope encryption for sensitive text (messages, comments, leave reasons).
/// Each workspace has its own data key; a leaked database row cannot be read without KMS,
/// and a row from one workspace cannot be decrypted as another's (workspace id is bound as AAD).
/// Format: version(1) | dataKeyId(16) | nonce(12) | tag(16) | ciphertext.
/// </summary>
public interface IFieldCipher
{
    Task<byte[]> EncryptAsync(Guid workspaceId, string plaintext, CancellationToken ct = default);
    Task<string> DecryptAsync(Guid workspaceId, byte[] cipher, CancellationToken ct = default);
    Task<byte[]> EncryptBytesAsync(Guid workspaceId, byte[] plaintext, CancellationToken ct = default);
    Task<byte[]> DecryptBytesAsync(Guid workspaceId, byte[] cipher, CancellationToken ct = default);
    Task EnsureWorkspaceKeyAsync(Guid workspaceId, CancellationToken ct = default);
    /// <summary>The workspace key new files use.</summary>
    Task<Guid> ActiveKeyIdAsync(Guid workspaceId, CancellationToken ct = default);
    /// <summary>A key for one file only, made from the workspace key (HKDF-SHA-256). Never stored.</summary>
    Task<byte[]> FileKeyAsync(Guid workspaceId, Guid keyId, Guid fileId, CancellationToken ct = default);
}

public sealed class FieldCipher(IServiceScopeFactory scopes, IKeyWrapper wrapper) : IFieldCipher
{
    private const byte Version = 1;
    private static readonly ConcurrentDictionary<Guid, byte[]> KeyCache = new();
    private static readonly ConcurrentDictionary<Guid, (DataKey Row, long Until)> Rows = new();

    private static byte[] Aad(Guid workspaceId, Guid keyId) =>
        [.. workspaceId.ToByteArray(), .. keyId.ToByteArray()];

    public async Task EnsureWorkspaceKeyAsync(Guid workspaceId, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.DataKeys.AnyAsync(k => k.WorkspaceId == workspaceId && k.Active, ct)) return;
        var id = Guid.NewGuid();
        var raw = RandomNumberGenerator.GetBytes(32);
        db.DataKeys.Add(new DataKey
        {
            Id = id,
            WorkspaceId = workspaceId,
            WrappedKey = await wrapper.WrapAsync(raw, Aad(workspaceId, id), ct),
            KekName = wrapper.KekName,
        });
        await db.SaveChangesAsync(ct);
        KeyCache[id] = raw;
    }

    private async Task<(Guid id, byte[] key)> ActiveKeyAsync(Guid workspaceId, CancellationToken ct)
    {
        await EnsureWorkspaceKeyAsync(workspaceId, ct);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.DataKeys.AsNoTracking()
            .Where(k => k.WorkspaceId == workspaceId && k.Active)
            .OrderByDescending(k => k.CreatedAt).FirstAsync(ct);
        return (row.Id, await KeyAsync(row, ct));
    }

    /// <summary>
    /// The key's row (still wrapped), remembered for a minute: a page of messages or a list of chats opens hundreds of texts with the same key.
    /// Which workspace it belongs to is checked every time, and a deleted key stops working within that minute.
    /// </summary>
    private async Task<DataKey> RowAsync(Guid keyId, CancellationToken ct)
    {
        if (Rows.TryGetValue(keyId, out var had) && had.Until > Environment.TickCount64) return had.Row;
        using var scope = scopes.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().DataKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Id == keyId, ct);
        if (row is null) { Rows.TryRemove(keyId, out _); throw new CryptographicException("Data key not found."); }
        Rows[keyId] = (row, Environment.TickCount64 + 60_000);
        return row;
    }

    private async Task<byte[]> KeyAsync(DataKey row, CancellationToken ct)
    {
        if (KeyCache.TryGetValue(row.Id, out var cached)) return cached;
        var raw = await wrapper.UnwrapAsync(row.WrappedKey, Aad(row.WorkspaceId, row.Id), ct);
        KeyCache[row.Id] = raw;
        return raw;
    }

    public async Task<Guid> ActiveKeyIdAsync(Guid workspaceId, CancellationToken ct = default) => (await ActiveKeyAsync(workspaceId, ct)).id;

    public async Task<byte[]> FileKeyAsync(Guid workspaceId, Guid keyId, Guid fileId, CancellationToken ct = default)
    {
        var row = await RowAsync(keyId, ct);
        if (row.WorkspaceId != workspaceId) throw new CryptographicException("Data key belongs to another workspace.");
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, await KeyAsync(row, ct), 32, fileId.ToByteArray(), "project-tracker file v2"u8.ToArray());
    }

    public Task<byte[]> EncryptAsync(Guid workspaceId, string plaintext, CancellationToken ct = default) =>
        EncryptBytesAsync(workspaceId, Encoding.UTF8.GetBytes(plaintext), ct);

    public async Task<string> DecryptAsync(Guid workspaceId, byte[] cipher, CancellationToken ct = default) =>
        Encoding.UTF8.GetString(await DecryptBytesAsync(workspaceId, cipher, ct));

    public async Task<byte[]> EncryptBytesAsync(Guid workspaceId, byte[] plaintext, CancellationToken ct = default)
    {
        var (id, key) = await ActiveKeyAsync(workspaceId, ct);
        var sealedBox = AesGcmBox.Seal(key, plaintext, Aad(workspaceId, id));
        return [Version, .. id.ToByteArray(), .. sealedBox];
    }

    public async Task<byte[]> DecryptBytesAsync(Guid workspaceId, byte[] cipher, CancellationToken ct = default)
    {
        if (cipher.Length < 17 || cipher[0] != Version) throw new CryptographicException("Unknown ciphertext format.");
        var keyId = new Guid(cipher.AsSpan(1, 16));
        var row = await RowAsync(keyId, ct);
        if (row.WorkspaceId != workspaceId) throw new CryptographicException("Data key belongs to another workspace.");
        var key = await KeyAsync(row, ct);
        return AesGcmBox.Open(key, cipher[17..], Aad(workspaceId, keyId));
    }
}
