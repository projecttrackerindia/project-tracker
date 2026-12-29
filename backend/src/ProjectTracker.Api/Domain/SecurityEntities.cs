using Microsoft.EntityFrameworkCore;

namespace ProjectTracker.Api.Domain;

/// <summary>Who has to use a second step when signing in.</summary>
public enum SecondStepFrom { Nobody, Admins, Everyone }
/// <summary>How long people stay signed in. See Services/Sessions.cs for the days.</summary>
public enum SessionLength { Standard, Week, Day }

/// <summary>
/// One sign-in on one browser. Looked at on every request, so ending it works at once. Refresh tokens belong to one of these and change every
/// few minutes; this row stays. The workspace is the one it has open now.
/// </summary>
public class SignInSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid WorkspaceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Written at most every few minutes.</summary>
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>The longest it can last, however much it is used. Roles and workspaces with stricter rules end it sooner.</summary>
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    /// <summary>"Chrome on Windows". No address and no place is kept.</summary>
    public string Device { get; set; } = "";
    /// <summary>When the second step was done in this sign-in. Empty: only the code from the email.</summary>
    public DateTimeOffset? SecondStepAt { get; set; }
}

/// <summary>A browser that someone has signed in on before, by a random cookie of ours. Only its hash is kept.</summary>
public class KnownBrowser
{
    public Guid UserId { get; set; }
    public required byte[] Hash { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Someone's authenticator app. The secret is encrypted with the key-encryption key, bound to the person.</summary>
public class SecondStep
{
    public Guid UserId { get; set; }
    public required byte[] SecretWrapped { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Empty until the first code from the app was right. Before that it protects nothing.</summary>
    public DateTimeOffset? ConfirmedAt { get; set; }
    /// <summary>The time-step of the last code that was used, so that no code works twice.</summary>
    public long LastStep { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset FailuresSince { get; set; }
}

/// <summary>For a lost phone. Each works once.</summary>
public class RecoveryCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public required byte[] Salt { get; set; }
    public required byte[] Hash { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum TicketStage { SecondStep, Invitation }
/// <summary>Between the right code and being signed in: the second step, or saying yes to an invitation. It opens nothing by itself.</summary>
public class SignInTicket
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public TicketStage Stage { get; set; }
    public required byte[] Hash { get; set; }
    /// <summary>Works only in the browser that typed the code.</summary>
    public required byte[] Browser { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? SecondStepAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public static class SecurityModel
{
    public static void AddSecurity(this ModelBuilder b)
    {
        b.Entity<SignInSession>().ToTable("Sessions").HasIndex(x => x.UserId);
        b.Entity<SignInSession>().HasIndex(x => x.WorkspaceId);
        b.Entity<SignInSession>().Property(x => x.Device).HasMaxLength(80);
        b.Entity<KnownBrowser>().ToTable("KnownBrowsers").HasKey(x => new { x.UserId, x.Hash });
        b.Entity<SecondStep>().ToTable("SecondSteps").HasKey(x => x.UserId);
        b.Entity<RecoveryCode>().ToTable("RecoveryCodes").HasIndex(x => x.UserId);
        b.Entity<SignInTicket>().ToTable("SignInTickets").HasIndex(x => x.Hash).IsUnique();
        b.Entity<User>().Property(x => x.Inbox).HasMaxLength(320).HasDefaultValue("");
        b.Entity<User>().HasIndex(x => x.Inbox);
        b.Entity<Workspace>().Property(x => x.InviteDomains).HasMaxLength(1000).HasDefaultValue("");
        b.Entity<Workspace>().Property(x => x.SecondStepFrom).HasDefaultValue(SecondStepFrom.Nobody);
        b.Entity<Workspace>().Property(x => x.SessionLength).HasDefaultValue(SessionLength.Standard);
        b.Entity<LoginCode>().Property(x => x.Letters).HasDefaultValue(false);
        b.Entity<LoginCode>().Property(x => x.Known).HasDefaultValue(false);
        b.Entity<RefreshToken>().HasIndex(x => x.SessionId);
    }
}
