using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using TmSpline.Cloud;

// Set for a minute when a return from Authentik failed and the sign-in is tried once more.
const string RetryCookie = "tmspline-retry";

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

var dataDir = Path.GetFullPath(config["Cloud:DataDir"] ?? "data", builder.Environment.ContentRootPath);
var releasesDir = Path.GetFullPath(config["Cloud:ReleasesDir"] ?? Path.Combine(dataDir, "releases"), builder.Environment.ContentRootPath);
// Screenshots for the start page (gallery.json + images): next to the data folder, not in the repository, as they show
// the game's own textures and blocks (from the user's block library).
var mediaDir = Path.GetFullPath(config["Cloud:MediaDir"] ?? Path.Combine(dataDir, "..", "media"), builder.Environment.ContentRootPath);
Directory.CreateDirectory(releasesDir);
// Who runs the site (Impressum, privacy page): site.json next to the data folder, kept out of the repository.
var siteFile = Path.GetFullPath(config["Cloud:SiteFile"] ?? Path.Combine(dataDir, "..", "site.json"), builder.Environment.ContentRootPath);
builder.Configuration.AddJsonFile(siteFile, optional: true, reloadOnChange: true);
builder.Services.Configure<SiteOperator>(config.GetSection("Site:Operator"));
var maxTrackBytes = config.GetValue("Cloud:MaxTrackBytes", 5_000_000);
var maxTracks = config.GetValue("Cloud:MaxTracksPerUser", 1000);
// All of a user's tracks together.
var maxUserBytes = config.GetValue("Cloud:MaxBytesPerUser", 200_000_000L);

builder.Services.AddSingleton(new TrackStore(Path.Combine(dataDir, "tmspline.db")));
builder.Services.AddSingleton(new Releases(releasesDir));
// Login cookies stay valid across restarts.
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys"))).SetApplicationName("TMSpline");
builder.Services.AddProblemDetails();
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = maxTrackBytes + 64_000);

// Behind Caddy: the scheme and client address come from its X-Forwarded headers (only trusted from the listed proxies).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in config.GetSection("Proxy:KnownProxies").Get<string[]>() ?? [])
        o.KnownProxies.Add(IPAddress.Parse(proxy));
});

// ---- login ---------------------------------------------------------------------------------------------------------
// Website: a cookie, signed in through Authentik (OpenID Connect, authorization code + PKCE).
// Desktop app: Authentik's access token as a bearer token (the app signs in with the same Authentik application).
// Development without Authentik: Auth:DevUser signs every request in as that user.
var devUser = builder.Environment.IsDevelopment() ? config["Auth:DevUser"] : null;
string[] webSchemes, apiSchemes;
var authentication = builder.Services.AddAuthentication(o =>
{
    o.DefaultScheme = devUser is null ? CookieAuthenticationDefaults.AuthenticationScheme : DevAuthentication.SchemeName;
    o.DefaultChallengeScheme = devUser is null ? "oidc" : DevAuthentication.SchemeName;
});
if (devUser is not null)
{
    authentication.AddScheme<AuthenticationSchemeOptions, DevAuthentication>(DevAuthentication.SchemeName, null);
    webSchemes = apiSchemes = [DevAuthentication.SchemeName];
}
else
{
    var authority = config["Auth:Authority"] is { Length: > 0 } a ? a
        : throw new InvalidOperationException("Auth:Authority is not set (Authentik's OpenID issuer URL).");
    var clientId = config["Auth:ClientId"] is { Length: > 0 } c ? c : throw new InvalidOperationException("Auth:ClientId is not set.");
    authentication
        .AddCookie(o =>
        {
            o.Cookie.Name = "tmspline";
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromDays(30);
            o.SlidingExpiration = true;
            o.LoginPath = "/login";
            // The API answers 401 instead of sending the app to a login page.
            o.Events.OnRedirectToLogin = c =>
            {
                if (c.Request.Path.StartsWithSegments("/api")) c.Response.StatusCode = StatusCodes.Status401Unauthorized;
                else c.Response.Redirect(c.RedirectUri);
                return Task.CompletedTask;
            };
        })
        .AddOpenIdConnect("oidc", o =>
        {
            o.Authority = authority;
            o.ClientId = clientId;
            o.ClientSecret = config["Auth:ClientSecret"];
            o.ResponseType = "code";
            o.UsePkce = true;
            o.Scope.Clear();
            foreach (var scope in new[] { "openid", "profile", "email" }) o.Scope.Add(scope);
            o.MapInboundClaims = false;
            o.GetClaimsFromUserInfoEndpoint = true;
            o.TokenValidationParameters.NameClaimType = "preferred_username";
            // Coming back from Authentik without this browser's sign-in (a sign-in page left open for too long, or
            // opened twice): sign in once more, which Authentik answers at once; a second failure in a row ends on
            // the start page with a note instead of an error page.
            o.Events.OnRemoteFailure = c =>
            {
                var again = !c.Request.Cookies.ContainsKey(RetryCookie);
                if (again)
                    c.Response.Cookies.Append(RetryCookie, "1", new CookieOptions
                        { MaxAge = TimeSpan.FromMinutes(1), HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax });
                c.Response.Redirect(again ? "/login" : "/?signin=failed");
                c.HandleResponse();
                return Task.CompletedTask;
            };
            o.Events.OnTokenValidated = c =>
            {
                if (c.Principal is { } user) c.HttpContext.RequestServices.GetRequiredService<TrackStore>().Touch(Users.Id(user), Users.Name(user));
                return Task.CompletedTask;
            };
        })
        .AddJwtBearer(o =>
        {
            o.Authority = authority;
            o.Audience = clientId;
            o.MapInboundClaims = false;
            o.TokenValidationParameters.NameClaimType = "preferred_username";
        });
    webSchemes = [CookieAuthenticationDefaults.AuthenticationScheme];
    apiSchemes = [Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme, CookieAuthenticationDefaults.AuthenticationScheme];
}
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("web", p => p.AddAuthenticationSchemes(webSchemes).RequireAuthenticatedUser());
    o.AddPolicy("api", p => p.AddAuthenticationSchemes(apiSchemes).RequireAuthenticatedUser());
});

var app = builder.Build();
app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
// Styles, scripts and the background: public, like the start page (everything with a user's content needs a login).
// "no-cache": the browser asks each time whether its copy is still the current one (a short "not modified" answer).
// Without it a browser goes on using the script and styles of the build before a deploy for hours, on a page that
// is already the new one: the start page then shows buttons the new script would have hidden.
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = f => f.Context.Response.Headers.CacheControl = "no-cache" });
app.UseAuthentication();
app.UseAuthorization();
// Pages are asked for anew each time, like the scripts and styles: an old copy of a page names old files.
app.Use(async (c, next) =>
{
    c.Response.OnStarting(() =>
    {
        if (c.Response.ContentType?.StartsWith("text/html") == true && c.Response.Headers.CacheControl.Count == 0)
            c.Response.Headers.CacheControl = "no-cache";
        return Task.CompletedTask;
    });
    await next();
});

// A page names its scripts and stylesheets with "?v=<hash of the file>", and is itself asked for anew each time
// ("no-cache", below). A browser that holds the files of the build before a deploy then never runs them on the new
// page: the old script sent every visitor of the now public start page to the sign-in, and the old styles showed what
// the page hides. The files only change with a deploy, which restarts the service, so each hash is taken once.
var assetStamps = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
string Stamped(string html) => Regex.Replace(html, """(?<=(?:href|src)=")/([\w.-]+\.(?:css|js))(?=")""", m =>
{
    var stamp = assetStamps.GetOrAdd(m.Groups[1].Value, name =>
    {
        var file = Path.Combine(app.Environment.WebRootPath, name);
        return File.Exists(file) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))[..12].ToLowerInvariant() : "";
    });
    return stamp.Length > 0 ? $"{m.Value}?v={stamp}" : m.Value;
});
var pages = Path.Combine(builder.Environment.ContentRootPath, "Pages");
var pageTexts = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
IResult Page(string file) => Results.Content(pageTexts.GetOrAdd(file, f => Stamped(File.ReadAllText(Path.Combine(pages, f)))), "text/html; charset=utf-8");

// ---- website -------------------------------------------------------------------------------------------------------
// The start page is public: what TMSpline is, with "Create account" and "Sign in" for visitors.
app.MapGet("/", () => Page("index.html"));
app.MapGet("/s/{share}", (string share) => Page("share.html")).RequireAuthorization("web");
// Public, like the law wants them: reachable without an account.
app.MapGet("/impressum", (IOptionsMonitor<SiteOperator> site) => Results.Content(Stamped(LegalPages.Impressum(site.CurrentValue)), "text/html; charset=utf-8"));
app.MapGet("/datenschutz", (IOptionsMonitor<SiteOperator> site) => Results.Content(Stamped(LegalPages.Datenschutz(site.CurrentValue)), "text/html; charset=utf-8"));
if (!app.Services.GetRequiredService<IOptionsMonitor<SiteOperator>>().CurrentValue.Complete)
    app.Logger.LogWarning("Site:Operator is incomplete ({File}): the Impressum shows no operator", siteFile);
app.MapGet("/login", (string? returnUrl, HttpContext c) =>
{
    var target = returnUrl is { } r && r.StartsWith('/') && !r.StartsWith("//") ? r : "/";
    if (devUser is null) return Results.Challenge(new AuthenticationProperties { RedirectUri = target });
    c.Response.Cookies.Delete(DevAuthentication.VisitorCookie);
    return Results.Redirect(target);
});
// Signups are open when Auth:SignupUrl names Authentik's signup flow (https://<authentik>/if/flow/<slug>/); without
// it accounts are by invitation and the start page says so. Read per request, so site.json can switch it. The flow
// ends by sending the new user to /login here, which signs them in.
string? SignupUrl() => config["Auth:SignupUrl"] is { Length: > 0 } url ? url : null;
app.MapGet("/signup", (HttpContext c) =>
    c.User.Identity?.IsAuthenticated == true || SignupUrl() is not { } url ? Results.Redirect("/")
    : devUser is not null ? Results.Redirect("/login")
    : Results.Redirect(url));
// Forgetting the cookie here is not a sign-out that lasts: Authentik still knows the browser, signs the same account
// in again without asking at the next "Sign in", and refuses its signup and password-reset pages. Auth:SignOutUrl
// names Authentik's sign-out flow (https://<authentik>/if/flow/tmspline-logout/), which ends that session too and
// sends the browser back here. Read per request, like the signup address.
string? SignOutUrl() => config["Auth:SignOutUrl"] is { Length: > 0 } url ? url : null;
app.MapPost("/logout", async (HttpContext c) =>
{
    if (devUser is not null)
    {
        c.Response.Cookies.Append(DevAuthentication.VisitorCookie, "1");
        return Results.Redirect("/");
    }
    await c.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect(SignOutUrl() ?? "/");
}).RequireAuthorization("web");
// The start page's screenshots are public with it.
app.MapGet("/media/{file}", (string file) =>
    MediaFiles.IsImage(file) && File.Exists(Path.Combine(mediaDir, file))
        ? Results.File(Path.Combine(mediaDir, file), MediaFiles.ContentType(file))
        : Results.NotFound());
app.MapGet("/download/{file}", (string file, Releases releases) =>
    releases.PathOf(file) is { } path ? Results.File(path, "application/octet-stream", file) : Results.NotFound())
    .RequireAuthorization("api");

// ---- API -----------------------------------------------------------------------------------------------------------
// Public: how the desktop app signs in (the same Authentik application as the website).
app.MapGet("/api/client", () => devUser is not null
    ? Results.Ok(new { dev = true })
    : Results.Ok(new { authority = config["Auth:Authority"], clientId = config["Auth:ClientId"] }));

// Public: what the start page shows a visitor (who is signed in, whether signups are open, the current version).
app.MapGet("/api/site", (HttpContext c, Releases releases) => Results.Ok(new
{
    user = c.User.Identity?.IsAuthenticated == true ? Users.Name(c.User) : null,
    signup = SignupUrl() is not null,
    version = releases.Latest()?.Version,
}));
// Public: the start page's screenshots, gallery.json in the media folder, [{ "image", "thumb", "caption" }], images that exist.
app.MapGet("/api/gallery", () =>
{
    var file = Path.Combine(mediaDir, "gallery.json");
    if (!File.Exists(file)) return Results.Ok(Array.Empty<GalleryImage>());
    var list = JsonSerializer.Deserialize<GalleryImage[]>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
    return Results.Ok(list
        .Where(g => MediaFiles.IsImage(g.Image) && File.Exists(Path.Combine(mediaDir, g.Image)))
        .Select(g => g with
        {
            Image = "/media/" + g.Image,
            Thumb = g.Thumb is { } t && MediaFiles.IsImage(t) && File.Exists(Path.Combine(mediaDir, t)) ? "/media/" + t : "/media/" + g.Image,
        }));
});

var api = app.MapGroup("/api").RequireAuthorization("api");
// Requests with the login cookie that change something must come from TMSpline's own pages (not another site's form).
api.AddEndpointFilter(async (context, next) =>
{
    var request = context.HttpContext.Request;
    if (!HttpMethods.IsGet(request.Method) && !request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        && request.Headers["X-TMSpline"] != "1")
        return Results.Problem("Missing X-TMSpline header.", statusCode: StatusCodes.Status400BadRequest);
    var user = context.HttpContext.User;
    context.HttpContext.RequestServices.GetRequiredService<TrackStore>().Touch(Users.Id(user), Users.Name(user));
    return await next(context);
});

api.MapGet("/me", (ClaimsPrincipal user) => new { id = Users.Id(user), name = Users.Name(user) });
api.MapGet("/app/latest", (Releases releases) => releases.Latest() is { } r ? Results.Ok(r) : Results.NoContent());
api.MapGet("/tracks", (ClaimsPrincipal user, TrackStore store) => store.List(Users.Id(user)));
api.MapGet("/tracks/{id}", (string id, ClaimsPrincipal user, TrackStore store) =>
    store.Get(Users.Id(user), id) is { } t
        ? Results.Text($$"""{"id":{{Json(t.Id)}},"name":{{Json(t.Name)}},"version":{{t.Version}},"updated":{{Json(t.Updated)}},"share":{{Json(t.Share)}},"data":{{t.Data}}}""",
            "application/json")
        : Results.NotFound());
api.MapPut("/tracks/{id}", (string id, SaveTrackRequest body, ClaimsPrincipal user, TrackStore store) =>
{
    if (!TrackIds.IsValid(id)) return Results.Problem("Invalid track id.", statusCode: StatusCodes.Status400BadRequest);
    if (body.Data.ValueKind != JsonValueKind.Object) return Results.Problem("data must be a track file (a JSON object).", statusCode: StatusCodes.Status400BadRequest);
    var data = body.Data.GetRawText();
    if (data.Length > maxTrackBytes) return Results.Problem("The track is too large.", statusCode: StatusCodes.Status413PayloadTooLarge);
    var name = (body.Name ?? "").Trim();
    if (name.Length is 0 or > 120) return Results.Problem("The track needs a name (at most 120 characters).", statusCode: StatusCodes.Status400BadRequest);
    var owner = Users.Id(user);
    if (body.BaseVersion is null && store.Get(owner, id) is null && store.Count(owner) >= maxTracks)
        return Results.Problem($"At most {maxTracks} tracks per user.", statusCode: StatusCodes.Status413PayloadTooLarge);
    return store.Save(owner, id, name, data, body.BaseVersion, maxUserBytes) switch
    {
        null => Results.NotFound(),
        { Saved: true } saved => Results.Ok(saved.Track),
        // (413, not 409: the app reads a 409 as "changed on another PC".)
        { Full: true } => Results.Problem(
            $"Your tracks take up more than {maxUserBytes / 1_000_000} MB online. Delete some you no longer need (Open… → Your tracks).",
            statusCode: StatusCodes.Status413PayloadTooLarge),
        // Saved elsewhere since the client loaded it: the client decides which version to keep.
        var conflict => Results.Conflict(conflict.Track),
    };
});
api.MapDelete("/tracks/{id}", (string id, ClaimsPrincipal user, TrackStore store) =>
    store.Delete(Users.Id(user), id) ? Results.NoContent() : Results.NotFound());

api.MapPost("/tracks/{id}/share", (string id, ClaimsPrincipal user, TrackStore store, HttpRequest request) =>
    store.Share(Users.Id(user), id) is { } share
        ? Results.Ok(new { share, url = $"{request.Scheme}://{request.Host}/s/{share}" })
        : Results.NotFound());
api.MapDelete("/tracks/{id}/share", (string id, ClaimsPrincipal user, TrackStore store) =>
    store.Unshare(Users.Id(user), id) ? Results.NoContent() : Results.NotFound());
api.MapGet("/shared/{share}", (string share, TrackStore store) =>
    store.Shared(share) is { } t
        ? Results.Text($$"""{"share":{{Json(t.Share)}},"name":{{Json(t.Name)}},"owner":{{Json(t.Owner)}},"updated":{{Json(t.Updated)}},"data":{{t.Data}}}""",
            "application/json")
        : Results.NotFound());

app.Run();

static string Json<T>(T value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

internal sealed record GalleryImage(string Image, string? Thumb, string? Caption);

internal static partial class MediaFiles
{
    public static bool IsImage(string name) => Pattern().IsMatch(name);

    public static string ContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".webp" => "image/webp",
        ".png" => "image/png",
        _ => "image/jpeg",
    };

    [GeneratedRegex(@"^[A-Za-z0-9_-][A-Za-z0-9_.-]{0,80}\.(webp|png|jpe?g)$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}

/// <summary>PUT /api/tracks/{id}: the track file, its name and the version the client last loaded (null: new or overwrite).</summary>
internal sealed record SaveTrackRequest(string? Name, JsonElement Data, long? BaseVersion);

internal static partial class TrackIds
{
    /// <summary>Ids are made by the client (UUIDs), so a track can be saved before it was ever online.</summary>
    public static bool IsValid(string id) => Pattern().IsMatch(id);

    [GeneratedRegex("^[A-Za-z0-9_-]{8,64}$")]
    private static partial Regex Pattern();
}

internal static class Users
{
    /// <summary>Authentik's subject id: stable for the account.</summary>
    public static string Id(ClaimsPrincipal user) => user.FindFirstValue("sub") ?? throw new InvalidOperationException("No sub claim.");

    public static string Name(ClaimsPrincipal user) =>
        user.FindFirstValue("preferred_username") ?? user.FindFirstValue("name") ?? user.FindFirstValue("nickname") ?? Id(user);
}

/// <summary>
/// Development only (Auth:DevUser): every request is signed in as that user, no Authentik needed. "Sign out" sets a
/// cookie that makes the browser a visitor until it signs in again, to see the public start page.
/// </summary>
internal sealed class DevAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IConfiguration configuration) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "dev";
    public const string VisitorCookie = "tmspline-dev-visitor";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Cookies.ContainsKey(VisitorCookie)) return Task.FromResult(AuthenticateResult.NoResult());
        var name = configuration["Auth:DevUser"]!;
        // X-Dev-User switches users (to try sharing between two accounts).
        if (Request.Headers["X-Dev-User"] is { Count: > 0 } other) name = other.ToString();
        var identity = new ClaimsIdentity([new Claim("sub", "dev-" + name), new Claim("preferred_username", name)], SchemeName, "preferred_username", null);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
