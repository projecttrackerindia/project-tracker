using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;

namespace ProjectTracker.Api.Services;

/// <summary>US dollars per million tokens. Writing to the prompt cache costs 1.25 times Input.</summary>
public sealed class AiPrice
{
    public decimal Input { get; set; }
    public decimal Output { get; set; }
    public decimal CacheRead { get; set; }
    /// <summary>Haiku 5.5 charges this many times more for a prompt over 100,000 tokens.</summary>
    public decimal LongPromptFactor { get; set; } = 1;
}

public sealed class AiOptions
{
    /// <summary>Server-side only. Empty means the assistant is not set up and stays hidden.</summary>
    public string AnthropicApiKey { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.anthropic.com";
    /// <summary>Notes to tasks, start my day, the weekly summary and the helpers on a task.</summary>
    public string QuickModel { get; set; } = "claude-haiku-5-5";
    /// <summary>Planning a project and answering questions.</summary>
    public string SmartModel { get; set; } = "claude-sonnet-5-5";
    public string QuickEffort { get; set; } = "low";
    public string SmartEffort { get; set; } = "medium";
    /// <summary>For the whole product. Once this month's estimate reaches it, the assistant pauses until the next month.</summary>
    public decimal MonthlyBudgetUsd { get; set; } = 25;
    /// <summary>Free workspaces pause at this part of the budget, so they can't use up what paying customers need.</summary>
    public decimal FreeShareOfBudget { get; set; } = 0.5m;
    /// <summary>What one workspace may cost in a month. Free: 1 dollar of 25. Paid: an amount per person, about a quarter of what the plan brings in, so no
    /// team costs more than it pays; never less than Free, and never more than 7.50 of the 25, so one company can't stop the others.</summary>
    public decimal FreeWorkspaceShare { get; set; } = 0.04m;
    public decimal TeamUsdPerPerson { get; set; } = 0.25m;
    public decimal BusinessUsdPerPerson { get; set; } = 0.50m;
    public decimal PaidWorkspaceShare { get; set; } = 0.3m;
    /// <summary>Requests a month: a fixed number on Free, and a number per person, shared by everyone, on paid plans.</summary>
    public int FreePerMonth { get; set; } = 30;
    public int TeamPerPerson { get; set; } = 25;
    public int BusinessPerPerson { get; set; } = 50;
    public int EnterprisePerPerson { get; set; } = 50;
    public int PerPersonPerDay { get; set; } = 40;
    public Dictionary<string, AiPrice> Prices { get; set; } = new()
    {
        ["claude-haiku-5-5"] = new() { Input = 0.10m, Output = 0.50m, CacheRead = 0.01m, LongPromptFactor = 5 },
        ["claude-sonnet-5-5"] = new() { Input = 2, Output = 10, CacheRead = 0.10m },
        ["claude-sonnet-5-6"] = new() { Input = 2, Output = 10, CacheRead = 0.10m },
        ["claude-opus-5-6"] = new() { Input = 4, Output = 20, CacheRead = 0.20m },
    };

    public bool Configured => AnthropicApiKey.Length > 0;
    public int Allowance(string plan, int people) => plan switch
    {
        "team" => TeamPerPerson * people, "business" => BusinessPerPerson * people, "enterprise" => EnterprisePerPerson * people, _ => FreePerMonth,
    };

    public decimal WorkspaceUsd(string plan, int people)
    {
        var free = MonthlyBudgetUsd * FreeWorkspaceShare;
        return plan == "free" ? free : Math.Min(Math.Max(free, (plan == "team" ? TeamUsdPerPerson : BusinessUsdPerPerson) * people), MonthlyBudgetUsd * PaidWorkspaceShare);
    }

    /// <summary>In millionths of a dollar. A model without a listed price is counted at the dearest one we know.</summary>
    public long CostMicroUsd(string model, AiTokens t)
    {
        var p = Prices.GetValueOrDefault(model) ?? Prices.Values.MaxBy(x => x.Output)!;
        var factor = t.Input + t.CacheRead + t.CacheWrite > 100_000 ? p.LongPromptFactor : 1;
        return (long)Math.Ceiling((t.Input * p.Input + t.CacheWrite * p.Input * 1.25m + t.CacheRead * p.CacheRead + t.Output * p.Output) * factor);
    }
}

public readonly record struct AiTokens(long Input, long Output, long CacheRead, long CacheWrite)
{
    public static AiTokens operator +(AiTokens a, AiTokens b) => new(a.Input + b.Input, a.Output + b.Output, a.CacheRead + b.CacheRead, a.CacheWrite + b.CacheWrite);
}

/// <summary>One call. Schema asks for an answer in that JSON shape; Tools lets the model ask for more facts first.</summary>
public sealed record AiRequest(string Model, string Effort, int MaxTokens, string System, JsonArray Messages, JsonObject? Schema = null, JsonArray? Tools = null, bool ToolsClosed = false);
public sealed record AiReply(string StopReason, JsonArray Content, AiTokens Usage)
{
    public string Text => string.Concat(Content.Where(b => (string?)b?["type"] == "text").Select(b => (string?)b!["text"]));
}

public interface IAiClient
{
    Task<AiReply> SendAsync(AiRequest request, CancellationToken ct);
}

/// <summary>Something the person can be told. Code is read by the app; MayHaveCost marks calls that Anthropic may still charge for.</summary>
public sealed class AiException(string message, int status = 503, string? code = null, bool mayHaveCost = false) : Exception(message)
{
    public int Status { get; } = status;
    public string? Code { get; } = code;
    public bool MayHaveCost { get; } = mayHaveCost;
}

/// <summary>Anthropic's Messages API. Neither the key nor anything people wrote is ever logged.</summary>
public sealed class AnthropicClient(HttpClient http, AiOptions options, ILogger<AnthropicClient> log) : IAiClient
{
    /// <summary>The last answer said the key is refused or out of credit. Shown on the owner's Health page.</summary>
    public static bool Refused { get; private set; }
    private const string Unavailable = "The assistant can't answer right now. Nothing was changed. Please try again in a few minutes.";
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonObject Body(AiRequest r)
    {
        static JsonObject Cache() => new() { ["type"] = "ephemeral" };
        var output = new JsonObject { ["effort"] = r.Effort };
        // The 5.5 models refuse a forced tool call, so fixed shapes are asked for with a response schema.
        if (r.Schema is not null) output["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = r.Schema.DeepClone() };
        var body = new JsonObject
        {
            ["model"] = r.Model, ["max_tokens"] = r.MaxTokens,
            // The instructions hold nothing about a customer, so every workspace shares one cached copy.
            ["system"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = r.System, ["cache_control"] = Cache() }),
            ["messages"] = r.Messages.DeepClone(), ["output_config"] = output,
        };
        if (r.Tools is not null)
        {
            body["tools"] = r.Tools.DeepClone();
            body["cache_control"] = Cache(); // each round re-reads the earlier ones at a twentieth of the price
            if (r.ToolsClosed) body["tool_choice"] = new JsonObject { ["type"] = "none" };
        }
        return body;
    }

    public async Task<AiReply> SendAsync(AiRequest request, CancellationToken ct)
    {
        var json = Body(request).ToJsonString(Plain);
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, options.BaseUrl.TrimEnd('/') + "/v1/messages") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            req.Headers.Add("x-api-key", options.AnthropicApiKey);
            req.Headers.Add("anthropic-version", "2026-10-21");
            try
            {
                using var res = await http.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if (res.IsSuccessStatusCode) { Refused = false; return Read(text); }
                var status = (int)res.StatusCode;
                // The error's type and Anthropic's request ID are enough to look it up; its text could repeat what a customer wrote.
                log.LogWarning("Claude answered {Status} {Type}, request {Id}", status, ErrorType(text), res.Headers.TryGetValues("request-id", out var ids) ? ids.First() : "unknown");
                // A refused key, no credit or no access won't fix itself: say so, so nobody waits "a few minutes" for it.
                if (status is 401 or 402 or 403) { Refused = true; throw new AiException("The AI agents are switched off at the moment: the connection to Claude needs the owner of Project Tracker. Nothing was changed.", code: "AI_KEY"); }
                if (attempt > 0 || (res.StatusCode != HttpStatusCode.TooManyRequests && status < 500)) { if (status < 500) Refused = false; throw new AiException(Unavailable); }
                var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1.5);
                await Task.Delay(wait > TimeSpan.FromSeconds(6) ? TimeSpan.FromSeconds(6) : wait, ct);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Claude did not answer in time");
                throw new AiException("The assistant took too long to answer. Nothing was changed. Try again, or ask for something smaller.", mayHaveCost: true);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                log.LogWarning("Claude could not be reached or sent an unreadable answer: {Kind}", ex.GetType().Name);
                throw new AiException(Unavailable, mayHaveCost: ex is not HttpRequestException);
            }
        }
    }

    private static AiReply Read(string text)
    {
        var r = JsonNode.Parse(text)!.AsObject();
        var u = r["usage"]!;
        long N(string name) => (long?)u[name] ?? 0;
        var content = r["content"]!.AsArray();
        return new((string?)r["stop_reason"] ?? "", (JsonArray)content.DeepClone(), new(N("input_tokens"), N("output_tokens"), N("cache_read_input_tokens"), N("cache_creation_input_tokens")));
    }

    private static string ErrorType(string text)
    {
        try { return (string?)JsonNode.Parse(text)?["error"]?["type"] ?? "unknown"; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return "unreadable"; }
    }
}

/// <summary>One started request: the cost held back for it until the real one is known.</summary>
public sealed class AiTicket(Guid usageId, long heldMicroUsd)
{
    public Guid UsageId { get; } = usageId;
    public long HeldMicroUsd { get; } = heldMicroUsd;
    public AiTokens Tokens { get; private set; }
    public long CostMicroUsd { get; private set; }
    public void Add(AiTokens t, long cost) { Tokens += t; CostMicroUsd += cost; }
}

public sealed record AiStatus(bool Available, bool Enabled, bool Paused, int Used, int Allowance, bool PerPerson, DateOnly RenewsOn, bool ShareUsed = false);

/// <summary>Counts requests, tokens and cost, and stops at the limits. Only numbers are stored: never a question or an answer.</summary>
public sealed class AiMeter(AppDbContext db, AiOptions options, BillingService billing, TimeProvider clock)
{
    public const string SwitchKey = "ai";
    private const long LockId = 7_202_612_230; // one short queue for the limit check, so parallel requests can't slip past it

    /// <summary>Months run on India time for everyone, like the rest of the product's billing.</summary>
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromMinutes(330)).DateTime);
    public DateOnly MonthStart => new(Today.Year, Today.Month, 1);

    public async Task<bool> SwitchedOffAsync(CancellationToken ct) => await db.PlatformSettings.AnyAsync(s => s.Key == SwitchKey && s.Value == "off", ct);
    public async Task<long> SpentAsync(CancellationToken ct) => await db.AiUsage.IgnoreQueryFilters().Where(u => u.Day >= MonthStart).SumAsync(u => (long?)u.CostMicroUsd, ct) ?? 0;

    private bool OverBudget(long spent, string plan) => spent >= (long)(options.MonthlyBudgetUsd * 1_000_000 * (plan == "free" ? options.FreeShareOfBudget : 1));

    /// <summary>What this workspace has used this month reaches its own part of the budget.</summary>
    private async Task<bool> ShareUsedAsync(string plan, int people, CancellationToken ct) =>
        (await db.AiUsage.Where(u => u.Day >= MonthStart).SumAsync(u => (long?)u.CostMicroUsd, ct) ?? 0) >= (long)(options.WorkspaceUsd(plan, people) * 1_000_000);

    public async Task<AiStatus> StatusAsync(Guid workspaceId, CancellationToken ct)
    {
        var enabled = await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.AiEnabledAt != null, ct);
        var plan = (await billing.CurrentAsync(workspaceId, ct)).Plan;
        var people = await db.Members.CountAsync(m => m.Status == MemberStatus.Active, ct);
        var used = await db.AiUsage.Where(u => u.Day >= MonthStart).SumAsync(u => (int?)u.Requests, ct) ?? 0;
        return new(options.Configured, enabled, options.Configured && (await SwitchedOffAsync(ct) || OverBudget(await SpentAsync(ct), plan)),
            used, options.Allowance(plan, people), plan != "free", MonthStart.AddMonths(1), options.Configured && await ShareUsedAsync(plan, people, ct));
    }

    /// <summary>Checks every limit, then counts the request and holds back its likely cost.</summary>
    public async Task<AiTicket> StartAsync(CurrentMember me, bool smart, CancellationToken ct)
    {
        if (!options.Configured) throw new AiException("The assistant isn't set up yet.", 409, "AI_NOT_SET_UP");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockId})", ct);
        var s = await StatusAsync(me.WorkspaceId, ct);
        if (!s.Enabled) throw new AiException("The assistant is off for this workspace. An owner or admin can turn it on in Settings.", 409, "AI_OFF");
        if (s.Paused) throw new AiException("The assistant is resting for now. Everything else works as usual.", 409, "AI_PAUSED");
        if (s.ShareUsed) throw new AiException($"Your workspace has used its share of the assistant for this month. It starts again on {s.RenewsOn:d MMMM}.", 409, "AI_LIMIT");
        if (s.Used >= s.Allowance) throw new AiException($"Your workspace has used its {s.Allowance} assistant requests for this month. They start again on {s.RenewsOn:d MMMM}.", 409, "AI_LIMIT");
        var row = await db.AiUsage.AsNoTracking().FirstOrDefaultAsync(u => u.MemberId == me.Id && u.Day == Today, ct);
        if (row?.Requests >= options.PerPersonPerDay) throw new AiException("You have used the assistant a lot today. Please carry on tomorrow.", 409, "AI_LIMIT");

        long held = smart ? 400_000 : 10_000; // about the dearest each can get
        if (row is null) { row = new AiUsage { MemberId = me.Id, Day = Today, Requests = 1, CostMicroUsd = held }; db.AiUsage.Add(row); await db.SaveChangesAsync(ct); }
        else await db.AiUsage.Where(u => u.Id == row.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.Requests, u => u.Requests + 1).SetProperty(u => u.CostMicroUsd, u => u.CostMicroUsd + held), ct);
        await tx.CommitAsync(ct);
        return new(row.Id, held);
    }

    /// <summary>Swaps the held cost for the real one. A request that never reached the model doesn't count; one that failed after it did still counts, because it cost money.</summary>
    public Task FinishAsync(AiTicket t, bool worked, bool costUnknown) =>
        db.AiUsage.Where(u => u.Id == t.UsageId).ExecuteUpdateAsync(x => x
            .SetProperty(u => u.Requests, u => u.Requests - (worked || costUnknown || t.CostMicroUsd > 0 ? 0 : 1))
            .SetProperty(u => u.CostMicroUsd, u => u.CostMicroUsd - (costUnknown ? 0 : t.HeldMicroUsd) + t.CostMicroUsd)
            .SetProperty(u => u.InputTokens, u => u.InputTokens + t.Tokens.Input)
            .SetProperty(u => u.OutputTokens, u => u.OutputTokens + t.Tokens.Output)
            .SetProperty(u => u.CacheReadTokens, u => u.CacheReadTokens + t.Tokens.CacheRead)
            .SetProperty(u => u.CacheWriteTokens, u => u.CacheWriteTokens + t.Tokens.CacheWrite), CancellationToken.None);
}
