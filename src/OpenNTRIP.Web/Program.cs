using LettuceEncrypt;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using OpenNTRIP.Core.Networking;
using OpenNTRIP.Web.Components;
using OpenNTRIP.Web.Data;
using OpenNTRIP.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var connectionString = builder.Configuration.GetConnectionString("Caster") ?? "Data Source=opentrip.db";
builder.Services.AddDbContextFactory<CasterDbContext>(options => options.UseSqlite(connectionString));

builder.Services.AddSingleton<MountPointAuthenticator>();
builder.Services.AddSingleton<DiagnosticLog>();
builder.Services.AddSingleton<CasterRegistry>();
builder.Services.AddSingleton<NtripCasterService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NtripCasterService>());

// ACME / Let's Encrypt via LettuceEncrypt. Development uses the ASP.NET Core dev certificate.
// Production needs LettuceEncrypt:DomainNames, EmailAddress and AcceptTermsOfService=true.
builder.Services.AddLettuceEncrypt();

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

using (var scope = app.Services.CreateScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<CasterDbContext>>();
    await using var db = await dbFactory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
