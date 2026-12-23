using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>Stands in for Razorpay: no test ever reaches the real one.</summary>
public sealed class FakeRazorpay : IRazorpay
{
    public sealed class Sub { public string Status = "created"; public DateTimeOffset? End; public int Paid; public long Upfront; public int Seats; public DateTimeOffset? Starts; public bool AtEnd; public List<RemotePayment> Payments = []; }
    public Dictionary<string, Sub> Subs { get; } = [];
    public List<long> Plans { get; } = [];
    public bool Down;
    private void Up() { if (Down) throw new BillingException("The payment service didn't answer."); }
    public Task<string> CreatePlanAsync(string name, string period, long perSeatPaise, CancellationToken ct) { Up(); Plans.Add(perSeatPaise); return Task.FromResult($"plan_{Plans.Count}"); }
    public Task<(string id, string payUrl)> CreateSubscriptionAsync(string planId, int seats, string period, DateTimeOffset? startsAt, long upfrontPaise, Dictionary<string, string> notes, CancellationToken ct)
    {
        Up(); var id = $"sub_{Subs.Count + 1}"; Subs[id] = new Sub { Seats = seats, Starts = startsAt, Upfront = upfrontPaise };
        return Task.FromResult((id, "https://rzp.io/i/" + id));
    }
    public Task<RemoteSubscription> GetSubscriptionAsync(string id, CancellationToken ct) { Up(); var s = Subs[id]; return Task.FromResult(new RemoteSubscription(s.Status, s.End, s.Paid)); }
    public Task<List<RemotePayment>> GetPaymentsAsync(string id, CancellationToken ct) { Up(); return Task.FromResult(Subs[id].Payments.ToList()); }
    public Task CancelAsync(string id, bool atCycleEnd, CancellationToken ct) { Up(); if (atCycleEnd) Subs[id].AtEnd = true; else Subs[id].Status = "cancelled"; return Task.CompletedTask; }
    public void Pay(string id, long paise, DateTimeOffset end) { var s = Subs[id]; s.Status = "active"; s.End = end; s.Paid++; s.Payments.Add(new($"pay_{id}_{s.Paid}", paise, DateTimeOffset.UtcNow)); }
}

public sealed class BillingTests(ApiFactory baseFactory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private readonly FakeRazorpay rzp = new();
    private WebApplicationFactory<Program> factory = null!;

    public async Task InitializeAsync()
    {
        await baseFactory.ResetDatabaseAsync();
        factory = baseFactory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Billing:RazorpayKeyId", "rzp_test_fake"); b.UseSetting("Billing:RazorpayKeySecret", "fake");
            b.UseSetting("Billing:RazorpayWebhookSecret", "hook"); b.UseSetting("Platform:Admins", "Boss@pt.in, second@pt.in");
            b.UseSetting("RateLimits:HeavyPerMinute", "1000");
            b.ConfigureTestServices(s => { s.RemoveAll<IRazorpay>(); s.AddSingleton<IRazorpay>(rzp); });
        });
    }
    public async Task DisposeAsync() => await factory.DisposeAsync();

    private async Task<(HttpClient http, JsonElement me)> SignInAsync(string email, string? workspace = null)
    {
        var c = factory.CreateClient();
        (await c.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var res = await c.PostAsJsonAsync("/api/auth/verify", new { email, code = await baseFactory.LatestCodeAsync(email), name = "Person", workspaceName = workspace, acceptTerms = true });
        var body = await Ok(res);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        return (c, body.GetProperty("me"));
    }
    private static async Task<JsonElement> Ok(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
    private static object Choose(string plan, string period, int seats) => new { plan, period, seats };
    private static async Task<(string plan, int? seats)> Current(HttpClient c)
    {
        var cur = (await Ok(await c.PostAsJsonAsync("/api/billing/refresh", new { }))).GetProperty("current");
        return (cur.GetProperty("plan").GetString()!, cur.GetProperty("seats").ValueKind == JsonValueKind.Null ? null : cur.GetProperty("seats").GetInt32());
    }
    private static Task<HttpResponseMessage> Invite(HttpClient c, params string[] emails) => c.PostAsJsonAsync("/api/members/invite", new { emails });

    [Fact]
    public async Task Free_stops_at_five_people_and_paying_adds_seats()
    {
        var (owner, _) = await SignInAsync("o@acme.in", "Acme");
        await Ok(await Invite(owner, "a@acme.in", "b@acme.in", "c@acme.in", "d@acme.in"));
        var full = await Invite(owner, "e@acme.in");
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Contains("SEATS_FULL", await full.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await Invite(owner, "a@acme.in")).StatusCode); // already here: needs no seat

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/billing/checkout", Choose("team", "yearly", 4))).StatusCode); // fewer seats than people
        var first = await Ok(await owner.PostAsJsonAsync("/api/billing/checkout", Choose("team", "yearly", 10)));
        Assert.Equal(199 * 12 * 100, rzp.Plans.Single()); // no GSTIN of ours is set, so no GST is added
        Assert.Equal(199L * 12 * 100 * 10, first.GetProperty("quote").GetProperty("dueNowPaise").GetInt64());
        // A second click opens the same payment page, not another subscription.
        Assert.Equal(first.GetProperty("url").GetString(), (await Ok(await owner.PostAsJsonAsync("/api/billing/checkout", Choose("team", "yearly", 10)))).GetProperty("url").GetString());
        Assert.Single(rzp.Subs);
        Assert.Equal(("free", (int?)5), await Current(owner)); // not paid yet

        rzp.Pay("sub_1", 2388000, DateTimeOffset.UtcNow.AddDays(365));
        Assert.Equal(("team", (int?)10), await Current(owner));
        await Ok(await Invite(owner, "e@acme.in"));
        await Current(owner);
        Assert.Single((await Ok(await owner.GetAsync("/api/billing"))).GetProperty("payments").EnumerateArray()); // stored once
        rzp.Subs["sub_1"].Status = "pending"; // the renewal fails, looked at twice
        await Current(owner); await Current(owner);
        using var scope = factory.Services.CreateScope();
        var mails = scope.ServiceProvider.GetRequiredService<ProjectTracker.Api.Data.AppDbContext>().OutboxEmails.Where(e => e.To == "o@acme.in" && e.Subject.Contains("payment")).ToList();
        Assert.Single(mails.Where(m => m.Subject == "We couldn't take the payment for Acme"));
        Assert.Equal(1, scope.ServiceProvider.GetRequiredService<ProjectTracker.Api.Data.AppDbContext>().OutboxEmails.Count(e => e.To == "o@acme.in" && e.Subject == "Payment received for Acme"));
    }

    [Fact]
    public async Task Moving_up_charges_only_the_difference_and_moving_down_waits()
    {
        var (owner, _) = await SignInAsync("o@acme.in", "Acme");
        await Ok(await owner.PostAsJsonAsync("/api/billing/checkout", Choose("team", "monthly", 6)));
        rzp.Pay("sub_1", 6 * 24900, DateTimeOffset.UtcNow.AddDays(15));
        await Current(owner);

        var up = (await Ok(await owner.PostAsJsonAsync("/api/billing/checkout", Choose("team", "monthly", 10)))).GetProperty("quote");
        Assert.InRange(up.GetProperty("dueNowPaise").GetInt64(), 49700, 49900); // 4 more people, half a month
        Assert.Equal(("team", (int?)6), await Current(owner));
        rzp.Subs["sub_2"].Status = "authenticated";
        Assert.Equal(("team", (int?)10), await Current(owner));
        Assert.True(rzp.Subs["sub_1"].AtEnd); // the old one must not renew

        var down = (await Ok(await owner.PostAsJsonAsync("/api/billing/checkout", Choose("team", "monthly", 3)))).GetProperty("quote");
        Assert.Equal(0, down.GetProperty("dueNowPaise").GetInt64());
        Assert.False(down.GetProperty("appliesNow").GetBoolean());
        rzp.Subs["sub_3"].Status = "authenticated";
        Assert.Equal(("team", (int?)10), await Current(owner)); // keeps what is paid for
        Assert.Equal("cancelled", rzp.Subs["sub_2"].Status);
    }

    [Fact]
    public async Task Cancelling_keeps_the_paid_days_and_a_failed_renewal_never_extends_them()
    {
        var (owner, _) = await SignInAsync("o@acme.in", "Acme");
        await Ok(await owner.PostAsJsonAsync("/api/billing/checkout", Choose("business", "monthly", 8)));
        var end = DateTimeOffset.UtcNow.AddDays(20);
        rzp.Pay("sub_1", 8 * 49900, end);
        await Current(owner);
        await Ok(await owner.PostAsJsonAsync("/api/billing/cancel", new { }));
        rzp.Subs["sub_1"].Status = "cancelled";
        Assert.Equal(("business", (int?)8), await Current(owner));

        using var scope = factory.Services.CreateScope();
        var s = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Subscriptions.SingleAsync();
        Assert.False(BillingService.Entitles(s, end.AddMinutes(1)));
        s.Status = "halted"; Assert.False(BillingService.Entitles(s, DateTimeOffset.UtcNow));

        var sub = rzp.Subs["sub_1"]; sub.Status = "pending"; sub.End = end.AddDays(30);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        s.Status = "active"; await db.SaveChangesAsync();
        await Current(owner);
        await db.Entry(s).ReloadAsync();
        Assert.InRange(s.PaidThrough!.Value, end.AddSeconds(-1), end.AddSeconds(1));
    }

    [Fact]
    public async Task Notices_need_the_right_signature_and_only_admins_see_billing()
    {
        var (owner, _) = await SignInAsync("o@acme.in", "Acme");
        await Ok(await Invite(owner, "dev@acme.in"));
        var (dev, _) = await SignInAsync("dev@acme.in");
        Assert.Equal(HttpStatusCode.Forbidden, (await dev.GetAsync("/api/billing")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dev.PostAsJsonAsync("/api/billing/checkout", Choose("team", "monthly", 5))).StatusCode);

        await Ok(await owner.PostAsJsonAsync("/api/billing/checkout", Choose("team", "monthly", 6)));
        rzp.Pay("sub_1", 6 * 24900, DateTimeOffset.UtcNow.AddDays(30));
        async Task<HttpStatusCode> Notice(string id, string secret)
        {
            var body = """{"event":"subscription.charged","payload":{"subscription":{"entity":{"id":"ID"}}}}""".Replace("ID", id);
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/razorpay") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            req.Headers.Add("X-Razorpay-Signature", Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))));
            return (await factory.CreateClient().SendAsync(req)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await Notice("sub_1", "wrong"));
        Assert.Equal(5, (await Ok(await owner.GetAsync("/api/billing"))).GetProperty("current").GetProperty("seats").GetInt32());
        Assert.Equal(HttpStatusCode.OK, await Notice("sub_1", "hook"));
        Assert.Equal(HttpStatusCode.OK, await Notice("sub_of_another_product", "hook"));
        Assert.Equal(6, (await Ok(await owner.GetAsync("/api/billing"))).GetProperty("current").GetProperty("seats").GetInt32());

        rzp.Down = true;
        Assert.Equal(HttpStatusCode.BadGateway, (await owner.PostAsJsonAsync("/api/billing/checkout", Choose("business", "monthly", 6))).StatusCode);
    }

    [Fact]
    public async Task Owner_panel_is_hidden_from_everyone_else_and_shows_no_customer_content()
    {
        var (owner, ownerMe) = await SignInAsync("o@acme.in", "Acme");
        Assert.False(ownerMe.GetProperty("isPlatformAdmin").GetBoolean());
        await Ok(await owner.PostAsJsonAsync("/api/projects", new { name = "Secret launch" }));
        foreach (var path in new[] { "overview", "workspaces", "users", "payments", "payments.csv", "settings", "audit", "privacy-requests" })
            Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/platform/" + path)).StatusCode);

        var (boss, bossMe) = await SignInAsync("boss@pt.in", "HQ");
        Assert.True(bossMe.GetProperty("isPlatformAdmin").GetBoolean());
        var ws = ownerMe.GetProperty("workspaceId").GetGuid();
        foreach (var path in new[] { "overview", "workspaces?q=acme", $"workspaces/{ws}", "users?q=o@acme", "payments", "payments.csv", "settings", "audit", "privacy-requests" })
        {
            var res = await boss.GetAsync("/api/platform/" + path);
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.IsSuccessStatusCode, $"{path}: {text}");
            Assert.DoesNotContain("Secret launch", text);
        }

        // Give a plan, then pause and reopen.
        await Ok(await boss.PutAsJsonAsync($"/api/platform/workspaces/{ws}/grant", new { plan = "enterprise", seats = (int?)null, until = (string?)null }));
        Assert.Equal(("enterprise", (int?)null), await Current(owner));
        await Ok(await boss.PostAsJsonAsync($"/api/platform/workspaces/{ws}/suspend", new { reason = "Unpaid invoice" }));
        var paused = await owner.GetAsync("/api/projects");
        Assert.Equal(HttpStatusCode.Forbidden, paused.StatusCode);
        Assert.Contains("WORKSPACE_PAUSED", await paused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await boss.PostAsJsonAsync($"/api/platform/workspaces/{bossMe.GetProperty("workspaceId").GetGuid()}/suspend", new { reason = "x" })).StatusCode);
        await Ok(await boss.PostAsJsonAsync($"/api/platform/workspaces/{ws}/reactivate", new { }));
        Assert.Single((await Ok(await owner.GetAsync("/api/projects"))).EnumerateArray()); // nothing was lost
        Assert.Contains("platform.workspace_paused", await (await owner.GetAsync("/api/audit")).Content.ReadAsStringAsync()); // the customer can see what we did

        // Close sign-ups: strangers are refused, invited people still get in.
        await Ok(await boss.PutAsJsonAsync("/api/platform/settings", new { signUpsOpen = false, announcement = "Maintenance on Sunday" }));
        Assert.Contains("Maintenance", await (await owner.GetAsync("/api/announcement")).Content.ReadAsStringAsync());
        await Ok(await Invite(owner, "new@acme.in"));
        await SignInAsync("new@acme.in");
        await factory.CreateClient().PostAsJsonAsync("/api/auth/start", new { email = "stranger@x.in" });
        var refused = await factory.CreateClient().PostAsJsonAsync("/api/auth/verify", new { email = "stranger@x.in", code = await baseFactory.LatestCodeAsync("stranger@x.in"), name = "S", workspaceName = "S", acceptTerms = true });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public void Gst_is_added_only_when_we_have_a_gst_number()
    {
        Assert.Equal(0, new BillingOptions().Gst);
        var team = PlanCatalog.Find("team")!;
        Assert.Equal(29382, PlanCatalog.PerSeatPaise(team, "monthly", new BillingOptions { Gstin = "33AAAAA0000A1Z5" }.Gst));
        Assert.Equal(281784, PlanCatalog.PerSeatPaise(team, "yearly", 18));
    }
}
