using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>Signing in, the way the app does it.</summary>
public static class TestAuth
{
    /// <summary>Types the code. Someone who isn't anywhere yet and was invited says yes to the newest invitation, as most tests want.</summary>
    public static async Task<HttpResponseMessage> VerifyAsync(this HttpClient c, object body)
    {
        var res = await c.PostAsJsonAsync("/api/auth/verify", body);
        if (!res.IsSuccessStatusCode) return res;
        await res.Content.LoadIntoBufferAsync();
        var next = JsonSerializer.Deserialize<JsonElement>(await res.Content.ReadAsStringAsync());
        if (!next.TryGetProperty("ticket", out var ticket) || next.GetProperty("secondStep").GetBoolean()) return res;
        return await c.PostAsJsonAsync("/api/auth/join", new { ticket = ticket.GetString(), id = next.GetProperty("invitations")[0].GetProperty("id").GetGuid(), name = body.GetType().GetProperty("name")?.GetValue(body) as string });
    }

    /// <summary>Says yes to every invitation that waits for someone who is signed in already.</summary>
    public static async Task JoinAllAsync(this HttpClient c)
    {
        foreach (var i in (await c.GetFromJsonAsync<JsonElement>("/api/me/invitations")).EnumerateArray())
            (await c.PostAsync($"/api/me/invitations/{i.GetProperty("id").GetGuid()}/join", null)).EnsureSuccessStatusCode();
    }

    /// <summary>A browser that keeps our own browser cookie but not the session, for tests that carry the session cookie by hand.</summary>
    public static HttpClient CreateBrowser(this WebApplicationFactory<Program> app) => app.CreateDefaultClient(new KeepsBrowserCookie());

    private sealed class KeepsBrowserCookie : DelegatingHandler
    {
        private string? _mine;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (_mine is not null)
            {
                var had = req.Headers.TryGetValues("Cookie", out var v) ? string.Join("; ", v) + "; " : "";
                req.Headers.Remove("Cookie"); req.Headers.Add("Cookie", $"{had}{TokenService.BrowserCookie}={_mine}");
            }
            var res = await base.SendAsync(req, ct);
            if (res.Headers.TryGetValues("Set-Cookie", out var set))
                foreach (var s in set) if (Regex.Match(s, $"^{TokenService.BrowserCookie}=([^;]+)") is { Success: true } m) _mine = m.Groups[1].Value;
            return res;
        }
    }

    /// <summary>A token without the emails, for tests about what a role may do.</summary>
    public static async Task<string> TokenAsync(IServiceProvider services, Member m)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var session = Sessions.Begin(m.User!, m, "Test", null);
        db.SignInSessions.Add(session);
        await db.SaveChangesAsync();
        return services.GetRequiredService<TokenService>().CreateAccessToken(m.User!, m, session.Id);
    }
}
