using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Features;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using ProjectTracker.Api.Services.Files;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---------- Options ----------
var authOptions = config.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton(config.GetSection("Smtp").Get<SmtpOptions>() ?? new SmtpOptions());
builder.Services.AddSingleton(config.GetSection("WhatsApp").Get<WhatsAppOptions>() ?? new WhatsAppOptions());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PlatformAdmins>();
builder.Services.AddScoped<OwnerAuth>();
builder.Services.AddScoped<CurrentOwner>();
builder.Services.AddSingleton(config.GetSection("Billing").Get<BillingOptions>() ?? new BillingOptions());
builder.Services.AddHttpClient<IRazorpay, Razorpay>(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddScoped<BillingService>();
builder.Services.AddSingleton(config.GetSection("Ai").Get<AiOptions>() ?? new AiOptions());
builder.Services.AddHttpClient<IAiClient, AnthropicClient>(c => c.Timeout = TimeSpan.FromSeconds(120));
builder.Services.AddScoped<AiMeter>();
builder.Services.AddScoped<AiFacts>();
builder.Services.AddScoped<AiAssistant>();

if (builder.Environment.IsProduction())
{
    ProductionGuard.Check(config, authOptions);
    // One JSON line per log entry: Cloud Logging indexes it and Error Reporting groups exceptions automatically.
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(o => { o.IncludeScopes = false; o.UseUtcTimestamp = true; });
}

// ---------- Data ----------
builder.Services.AddScoped<TenantContext>();
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(config.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default is not set.")));

// ---------- Security services ----------
builder.Services.AddSingleton<IKeyWrapper>(sp => config["Encryption:Provider"] switch
{
    "GcpKms" => new GcpKmsKeyWrapper(config),
    _ => new LocalKeyWrapper(config),
});
builder.Services.AddSingleton<IFieldCipher, FieldCipher>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<LoginCodeService>();
builder.Services.AddScoped<SecondSteps>();
builder.Services.AddScoped<Entrance>();
builder.Services.AddSingleton<AskLimit>();
builder.Services.AddSingleton<SignUpLimit>();
builder.Services.AddScoped<CurrentMember>();

// ---------- Files and calls ----------
if (config["Files:Provider"] == "Gcs") builder.Services.AddSingleton<IBlobStore, GcsBlobStore>();
else builder.Services.AddSingleton<IBlobStore, LocalBlobStore>();
builder.Services.AddSingleton<FileVault>();
builder.Services.AddFileChecks();
builder.Services.AddSingleton<FileChecker>();
builder.Services.AddHttpClient("google", c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<GoogleMeet>();
builder.Services.AddScoped<MeetHost>();

// ---------- Domain services ----------
builder.Services.AddScoped<HoursCalculator>();
builder.Services.AddScoped<HoursToday>();
builder.Services.AddScoped<WeekSend>();
builder.Services.AddSingleton<PressKeys>();
builder.Services.AddScoped<Presses>();
builder.Services.AddScoped<ApprovalRouter>();
builder.Services.AddScoped<LeaveBook>();
builder.Services.AddScoped<Leaving>();
builder.Services.AddScoped<Erasure>();
builder.Services.AddScoped<WeeklyReportService>();
builder.Services.AddSingleton<EmailLinks>();
builder.Services.AddScoped<EmailOutbox>();
builder.Services.AddScoped<MailGroups>();
builder.Services.AddScoped<Notifier>();
builder.Services.AddScoped<Audit>();
builder.Services.AddScoped<ChatSearch>();
builder.Services.AddLive();
if (config["Email:Provider"] == "Smtp") builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
else builder.Services.AddSingleton<IEmailSender, LogEmailSender>();
if (config["WhatsApp:Provider"] == "CloudApi") builder.Services.AddHttpClient<IWhatsAppSender, CloudApiWhatsAppSender>();
else builder.Services.AddSingleton<IWhatsAppSender, LogWhatsAppSender>();
if (config.GetValue("Workers:Enabled", true))
{
    builder.Services.AddHostedService<OutboxWorker>();
    builder.Services.AddHostedService<SchedulerWorker>();
    builder.Services.AddHostedService<RetentionWorker>();
    builder.Services.AddHostedService<BillingWorker>();
    builder.Services.AddHostedService<FileSweeper>();
    builder.Services.AddHostedService<LiveSessionSweeper>();
}

// ---------- Web ----------
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.Converters.Add(new Numbers.DoubleGuard()); o.SerializerOptions.Converters.Add(new Numbers.DecimalGuard());
});
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false); // a request that can't be read is a 400 in development too, as in production
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<HubLimits>();
builder.Services.AddSingleton<LiveSessionFilter>();
var signalR = builder.Services.AddSignalR(o => { o.AddFilter(typeof(HubLimits)); o.AddFilter(typeof(LiveSessionFilter)); });
// With more than one API instance, live chat events must travel between them: set Redis:ConnectionString (Memorystore).
if (config["Redis:ConnectionString"] is { Length: > 0 } redis) signalR.AddStackExchangeRedis(redis, o => o.Configuration.ChannelPrefix = StackExchange.Redis.RedisChannel.Literal("pt"));
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>();
// Bodies are small JSON; CSV import and the 5 MB parts of files raise their own limits.
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 2 * 1024 * 1024);
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // How many proxies append to X-Forwarded-For in front of us. Rate limits key on the client address, so this must
    // match the deployment: 1 for Cloud Run alone, 2 behind the external load balancer. Values to the left are ignored.
    o.ForwardLimit = config.GetValue("Network:ForwardLimit", 1);
    o.KnownIPNetworks.Clear(); o.KnownProxies.Clear(); // Cloud Run / load balancer terminates TLS in front of us
});
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins((config["App:AllowedOrigins"] ?? "http://localhost:5173").Split(',', StringSplitOptions.RemoveEmptyEntries))
    .AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = authOptions.Issuer, ValidAudience = authOptions.Issuer,
        IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(authOptions.JwtKey)),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha512],
        ClockSkew = TimeSpan.FromSeconds(30),
    };
    // Browsers can't set headers on WebSockets, so the chat hub takes the token from the query string.
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            if (ctx.HttpContext.Request.Path.StartsWithSegments("/hubs") && ctx.Request.Query.TryGetValue("access_token", out var t))
                ctx.Token = t;
            return Task.CompletedTask;
        },
    };
});
builder.Services.AddAuthorizationBuilder().AddPolicy("member", p => p.RequireAuthenticatedUser()
    .RequireAssertion(ctx => ctx.Resource is HttpContext http && http.RequestServices.GetRequiredService<CurrentMember>().IsSignedIn));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", http => RateLimitPartition.GetFixedWindowLimiter(ClientIp.Key(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("Auth:RateLimitPerMinute", 10), Window = TimeSpan.FromMinutes(1) }));
    // Session renewal happens on every page load, so it gets a looser limit than sending or checking codes.
    o.AddPolicy("session", http => RateLimitPartition.GetFixedWindowLimiter(ClientIp.Key(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("Auth:SessionRateLimitPerMinute", 120), Window = TimeSpan.FromMinutes(1) }));
    string Caller(HttpContext http) => http.User.FindFirst("sub")?.Value ?? ClientIp.Key(http);
    // Expensive or outward-facing actions: exports, imports, invitations, test emails.
    o.AddPolicy("heavy", http => RateLimitPartition.GetFixedWindowLimiter(Caller(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:HeavyPerMinute", 10), Window = TimeSpan.FromMinutes(1) }));
    // Chat messages and comments: plenty for people, not for a script flooding a channel.
    o.AddPolicy("chat", http => RateLimitPartition.GetFixedWindowLimiter(Caller(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:ChatPerMinute", 60), Window = TimeSpan.FromMinutes(1) }));
    // Reads and decrypts up to 20,000 messages each time (ChatSearch).
    o.AddPolicy("search", http => RateLimitPartition.GetFixedWindowLimiter(Caller(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:SearchPerMinute", 20), Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("files", http => RateLimitPartition.GetFixedWindowLimiter(Caller(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:FilesPerMinute", 60), Window = TimeSpan.FromMinutes(1) }));
    // Parts of files: 240 of 5 MB is more than a gigabyte a minute. The app waits and goes on when told to slow down.
    o.AddPolicy("parts", http => RateLimitPartition.GetFixedWindowLimiter(Caller(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:FilePartsPerMinute", 240), Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("downloads", http => RateLimitPartition.GetFixedWindowLimiter(Caller(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:DownloadsPerMinute", 120), Window = TimeSpan.FromMinutes(1) }));
    // The assistant costs money per request; its monthly and daily limits are in AiMeter.
    o.AddPolicy("ai", http => RateLimitPartition.GetFixedWindowLimiter(Caller(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:AiPerMinute", 8), Window = TimeSpan.FromMinutes(1) }));
    // Everything in a workspace, files included: one at a time, and a few a day. Counted a person, so somebody who may not download can't use up the owner's.
    o.AddPolicy("export", http => RateLimitPartition.Get(Caller(http), _ => RateLimiter.CreateChained(
        new ConcurrencyLimiter(new() { PermitLimit = 1 }), new FixedWindowRateLimiter(new() { PermitLimit = config.GetValue("RateLimits:ExportsPerDay", 5), Window = TimeSpan.FromDays(1) }))));
    o.OnRejected = async (ctx, ct) =>
    {
        if (ctx.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == "export")
            await Results.Problem("Everything can be downloaded a few times a day, one download at a time. Please try again later.", statusCode: 429, title: "EXPORT_LIMIT").ExecuteAsync(ctx.HttpContext);
    };
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => RateLimitPartition.GetSlidingWindowLimiter(
        http.User.FindFirst("sub")?.Value ?? ClientIp.Key(http),
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:RequestsPerMinute", 600), Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 }));
});

var app = builder.Build();

if (WorkCalendar.India.BaseUtcOffset != TimeSpan.FromMinutes(330)) throw new InvalidOperationException("The server's time zone list is missing or wrong.");

// "import-earlier check|run": brings workspaces over from the earlier product's database, then exits. Never starts the web app.
if (args is ["import-earlier", ..])
{
    var from = new Npgsql.NpgsqlConnectionStringBuilder(config.GetConnectionString("Default")) { Database = config["EarlierDatabase"] ?? "earlier" };
    await using var source = Npgsql.NpgsqlDataSource.Create(from);
    Environment.ExitCode = await new EarlierImport(app.Services.GetRequiredService<IServiceScopeFactory>(), source, args.ElementAtOrDefault(1) == "run", Console.WriteLine).RunAsync(default) ? 0 : 1;
    return;
}

// "owner-key [reset]": prints a one-time key with which the owner's sign-in may add a passkey, then exits. Reset: forgets all passkeys and codes first.
if (args is ["owner-key", ..])
{
    if (args is not (["owner-key"] or ["owner-key", "reset"])) { Console.Error.WriteLine("Say owner-key, or owner-key reset"); Environment.ExitCode = 1; return; }
    using var scope = app.Services.CreateScope();
    Console.WriteLine(await scope.ServiceProvider.GetRequiredService<OwnerAuth>().MakeSetupKeyAsync(args.Length == 2, default));
    return;
}

// "link-subtasks check|run": after that import, turns "Part of: ..." in the text of a task into a real sub-task, then exits.
if (args is ["link-subtasks", ..])
{
    await using var source = Npgsql.NpgsqlDataSource.Create(config.GetConnectionString("Default")!);
    Environment.ExitCode = await new SubtaskLinks(source, args.ElementAtOrDefault(1) == "run", Console.WriteLine).RunAsync(default) ? 0 : 1;
    return;
}

// "name-imported check|run": names the stage plans and notes of the import after their projects, then exits.
if (args is ["name-imported", ..])
{
    if (args is not ["name-imported", "check" or "run"]) { Console.Error.WriteLine("Say check or run"); Environment.ExitCode = 1; return; }
    await NameImported.RunAsync(app.Services, args[1] == "run", Console.WriteLine);
    return;
}

// "moved-mail check|queue <time> <address...>" and "moved-mail cancel": one email to people from the earlier product who haven't signed in since, then exits.
if (args is ["moved-mail", ..])
{
    using var scope = app.Services.CreateScope();
    var mails = scope.ServiceProvider.GetRequiredService<MailGroups>();
    if (args is ["moved-mail", "cancel"]) { Console.WriteLine($"{await mails.CancelMovedAsync(default)} taken back"); return; }
    if (args is not ["moved-mail", "check" or "queue", var when, _, ..] || !DateTimeOffset.TryParse(when, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) || at < DateTimeOffset.UtcNow)
    { Console.Error.WriteLine("Say check or queue, a time to come like 2030-01-31T10:30+05:30, and the addresses; or cancel"); Environment.ExitCode = 1; return; }
    foreach (var line in await mails.QueueMovedAsync(args[3..], at, args[1] == "queue", default)) Console.WriteLine(line);
    return;
}

if (config.GetValue("Database:AutoMigrate", false))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
    h["Cache-Control"] = "no-store";
    await next();
});
app.UseCors();
app.UseAuthentication();
app.UseMiddleware<CurrentMemberMiddleware>();
app.UseRateLimiter();
app.UseAuthorization();

app.MapHealthChecks("/health");
// A live connection ends with the token it came with; the page connects again by itself if it is still signed in.
app.MapHub<ChatHub>("/hubs/chat", o => o.CloseOnAuthenticationExpiration = true).RequireAuthorization("member");
AuthEndpoints.Map(app);
SecurityEndpoints.Map(app);
WorkspaceEndpoints.Map(app);
WorkEndpoints.Map(app);
TimeEndpoints.Map(app);
PeopleEndpoints.Map(app);
LeaveEndpoints.Map(app);
AccountEndpoints.Map(app);
HolidayEndpoints.Map(app);
InsightEndpoints.Map(app);
ExtrasEndpoints.Map(app);
FileEndpoints.Map(app);
CallEndpoints.Map(app);
BillingEndpoints.Map(app);
OwnerEndpoints.Map(app);
PlatformEndpoints.Map(app);
AiEndpoints.Map(app);
EmailEndpoints.Map(app);
PresenceEndpoints.Map(app);
ReceiptEndpoints.Map(app);
ChatEndpoints.Map(app);
RoleEndpoints.Map(app);
SafetyEndpoints.Map(app);

app.Run();

public partial class Program;

/// <summary>Refuses to start in production with missing or development secrets.</summary>
public static class ProductionGuard
{
    public static void Check(IConfiguration config, AuthOptions auth)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(auth.JwtKey) || auth.JwtKey.StartsWith("DEV") || Bytes(auth.JwtKey) < 64) problems.Add("Auth:JwtKey (64+ random bytes, base64)");
        if (string.IsNullOrWhiteSpace(auth.CodePepper) || auth.CodePepper.StartsWith("DEV") || Bytes(auth.CodePepper) < 32) problems.Add("Auth:CodePepper (32+ random bytes, base64)");
        if (!(config["App:PublicUrl"] ?? "").StartsWith("https://")) problems.Add("App:PublicUrl must be https");
        var origins = (config["App:AllowedOrigins"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (origins.Length == 0 || origins.Any(o => !o.StartsWith("https://") || o.Contains('*'))) problems.Add("App:AllowedOrigins must list https origins only");
        if (!auth.SecureCookies) problems.Add("Auth:SecureCookies must be true");
        if (config["Encryption:Provider"] != "GcpKms" && (config["Encryption:LocalMasterKey"] ?? "").StartsWith("DEV")) problems.Add("Encryption (use GcpKms)");
        if (config["Files:Provider"] != "Gcs" && string.IsNullOrWhiteSpace(config["Files:LocalPath"])) problems.Add("Files (use Gcs, or set Files:LocalPath to a lasting private folder)");
        if (config["Ai:BaseUrl"] is { Length: > 0 } ai && !ai.StartsWith("https://")) problems.Add("Ai:BaseUrl must be https");
        if (config["Email:Provider"] != "Smtp") problems.Add("Email:Provider must be Smtp");
        if (problems.Count > 0) throw new InvalidOperationException("Not safe for production: " + string.Join(", ", problems));
    }

    private static int Bytes(string b64)
    {
        try { return Convert.FromBase64String(b64).Length; } catch (FormatException) { return 0; }
    }
}
