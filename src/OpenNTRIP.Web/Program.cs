using LettuceEncrypt;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using OpenNTRIP.Core.Networking;
using OpenNTRIP.Web.Components;
using OpenNTRIP.Web.Data;
using OpenNTRIP.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// Cap graceful-shutdown wait: open Blazor Server circuits otherwise hold shutdown for the 30s default.
builder.Services.Configure<HostOptions>(options =>
    options.ShutdownTimeout = TimeSpan.FromSeconds(5));

builder.Services.AddHttpContextAccessor();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        // SameAsRequest so the cookie works when the UI is reached over plain HTTP
        // (e.g. docker default http://127.0.0.1:8080) and stays Secure over HTTPS.
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Cookie.SameSite = SameSiteMode.Lax;
    });
builder.Services.AddAuthorization();
builder.Services.AddSingleton<AppAuthService>();

var connectionString = builder.Configuration.GetConnectionString("Caster") ?? "Data Source=opentrip.db";
builder.Services.AddDbContextFactory<CasterDbContext>(options => options.UseSqlite(connectionString));

builder.Services.AddSingleton<MountPointAuthenticator>();
builder.Services.AddSingleton<DiagnosticLog>();
builder.Services.AddSingleton<NtfyNotifier>();
builder.Services.AddSingleton<BlockService>();
builder.Services.AddSingleton<CasterRegistry>();
builder.Services.AddSingleton<NtripCasterService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NtripCasterService>());

// ACME / Let's Encrypt via LettuceEncrypt. Development uses the ASP.NET Core dev certificate.
// Production needs LettuceEncrypt:DomainNames, EmailAddress and AcceptTermsOfService=true.
// ACME account keys and certificates persist under LettuceEncrypt:PersistDirectory so they
// survive restarts (in Docker this must be the writable /data volume, root fs is read-only).
var lettucePersistDirectory = builder.Configuration["LettuceEncrypt:PersistDirectory"];
if (string.IsNullOrWhiteSpace(lettucePersistDirectory))
{
    lettucePersistDirectory = Path.Combine(builder.Environment.ContentRootPath, "lettuceencrypt");
}

builder.Services.AddLettuceEncrypt()
    .PersistDataToDirectory(new DirectoryInfo(lettucePersistDirectory), pfxPassword: null);

var httpsPort = builder.Configuration.GetValue("Management:HttpsPort", 443);
var httpPort = builder.Configuration.GetValue("Management:HttpPort", 80);
var httpsAddresses = ListenAddressResolver.Resolve(builder.Configuration["Management:HttpsAddress"]);
var httpAddresses = ListenAddressResolver.Resolve(builder.Configuration["Management:HttpAddress"]);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    var appServices = kestrel.ApplicationServices;

    void Listen(ListenAddresses addresses, int port, Action<ListenOptions>? configure = null)
    {
        if (addresses.Any)
        {
            if (configure is null)
            {
                kestrel.ListenAnyIP(port);
            }
            else
            {
                kestrel.ListenAnyIP(port, configure);
            }

            return;
        }

        foreach (var address in addresses.Addresses)
        {
            if (configure is null)
            {
                kestrel.Listen(address, port);
            }
            else
            {
                kestrel.Listen(address, port, configure);
            }
        }
    }

    Listen(httpsAddresses, httpsPort, listen => listen.UseHttps(https => https.UseLettuceEncrypt(appServices)));

    // The HTTP port serves ACME HTTP-01 challenges through LettuceEncrypt's middleware. Do not add HTTPS
    // redirection or anything else that would intercept /.well-known/acme-challenge/*.
    Listen(httpAddresses, httpPort);
});

var app = builder.Build();

var appAuth = app.Services.GetRequiredService<AppAuthService>();
if (appAuth.IsConfigured)
{
    app.Logger.LogInformation("Management UI password sign-in is enabled.");
}
else
{
    app.Logger.LogWarning("App:Password is not configured (set App__Password in .env or configuration); management UI sign-in will reject every password.");
}

using (var scope = app.Services.CreateScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<CasterDbContext>>();
    await using var db = await dbFactory.CreateDbContextAsync();
    await BlockedTargetSchemaRepair.RepairAsync(db);
    await db.Database.MigrateAsync();
}

await app.Services.GetRequiredService<BlockService>().InitializeAsync();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

// Login endpoint (separate from Razor Component to avoid ambiguous match)
app.MapPost("/login-handler", async (HttpContext ctx, AppAuthService auth) =>
{
    var form = await ctx.Request.ReadFormAsync();
    var password = form["password"].ToString();
    var returnUrl = form["returnUrl"].ToString();

    if (auth.Verify(password))
    {
        var claims = new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "admin") };
        var identity = new System.Security.Claims.ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new System.Security.Claims.ClaimsPrincipal(identity);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new AuthenticationProperties { IsPersistent = true });
        ctx.Response.Redirect(string.IsNullOrEmpty(returnUrl) ? "/" : returnUrl);
    }
    else
    {
        ctx.Response.Redirect("/login?error=1" + (string.IsNullOrEmpty(returnUrl) ? "" : $"&returnUrl={Uri.EscapeDataString(returnUrl)}"));
    }
});

// Logout endpoint
app.MapPost("/logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    ctx.Response.Redirect("/login");
});

// Require auth for all Razor Components (Login page uses [AllowAnonymous])
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization();

app.Run();
