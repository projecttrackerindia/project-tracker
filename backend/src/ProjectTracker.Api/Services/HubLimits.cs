using Microsoft.AspNetCore.SignalR;

namespace ProjectTracker.Api.Services;

/// <summary>
/// The rate limits of the web server see a live connection as one request, however much is sent over it. So each connection has two
/// allowances of its own that fill up again: a small one for "is typing", which is dropped quietly, and one for everything else.
/// </summary>
public sealed class HubLimits(TimeProvider clock) : IHubFilter
{
    private sealed class Allowance(int most, double perSecond, long now)
    {
        private double _used; private long _at = now;
        public bool Take(TimeProvider clock)
        {
            lock (this)
            {
                var now = clock.GetTimestamp();
                _used = Math.Max(0, _used - clock.GetElapsedTime(_at, now).TotalSeconds * perSecond); _at = now;
                if (_used + 1 > most) return false;
                _used++; return true;
            }
        }
    }

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext call, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var typing = call.HubMethodName == nameof(Features.ChatHub.Typing);
        var key = typing ? "allowance:typing" : "allowance";
        Allowance mine;
        lock (call.Context.Items)
        {
            if (call.Context.Items.TryGetValue(key, out var had)) mine = (Allowance)had!;
            else call.Context.Items[key] = mine = typing ? new(10, 1, clock.GetTimestamp()) : new(60, 2, clock.GetTimestamp());
        }
        if (mine.Take(clock)) return await next(call);
        return typing ? null : throw new HubException("That was a lot at once. Please wait a moment.");
    }
}
