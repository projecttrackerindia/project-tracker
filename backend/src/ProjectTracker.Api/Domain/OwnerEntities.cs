namespace ProjectTracker.Api.Domain;

/// <summary>One sign-in of the people who run the product. It has nothing to do with a workspace, and a member's sign-in never becomes one.</summary>
public class OwnerSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public required byte[] TokenHash { get; set; }
    public string Device { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastUsedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    /// <summary>When a passkey was last used here. Null: only the emailed code so far, which opens nothing.</summary>
    public DateTimeOffset? SecondStepAt { get; set; }
    /// <summary>The one-time key from the server was given here, so a passkey may be added.</summary>
    public DateTimeOffset? SetupAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    /// <summary>What the browser was last asked to sign. Used once.</summary>
    public string? Challenge { get; set; }
}

public class OwnerPasskey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public required byte[] CredentialId { get; set; }
    public required byte[] PublicKey { get; set; }
    public long SignCount { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
}

/// <summary>For a lost passkey. Kept only as a hash, and each works once.</summary>
public class OwnerRecoveryCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public required byte[] Hash { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}
