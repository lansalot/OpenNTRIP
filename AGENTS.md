# AGENTS.md

NTRIP caster in .NET 10 (C#). Management UI is Blazor Server over HTTPS 443 (Let's Encrypt/ACME via LettuceEncrypt). NTRIP TCP listener runs on 2101. Storage is SQLite + EF Core. Connected bases/rovers and their positions are shown on a map in the management UI only.

## Commands

- Build: `dotnet build OpenNTRIP.sln`
- Test: `dotnet test OpenNTRIP.sln` (xUnit v2 via VSTest; covers `OpenNTRIP.Core` only)
- Single test: `dotnet test tests/OpenNTRIP.Tests --filter "FullyQualifiedName~GgaParserTests"`
- Dev run: `dotnet run --project src/OpenNTRIP.Web` — binds the real ports 443, 80 and 2101 because `Program.cs` calls `Kestrel.ListenAnyIP` explicitly, which overrides launchSettings URLs. Override per run with env vars `Management__HttpsPort`, `Management__HttpPort`, `Ntrip__Port`, `ConnectionStrings__Caster=Data Source=<path>`.
- Add migration: `dotnet ef migrations add <Name> --project src/OpenNTRIP.Web --output-dir Data/Migrations`, then rebuild. The app runs `Database.MigrateAsync()` at startup; no `database update` needed. `dotnet ef` is 10.0.2 while runtime packages are 10.0.16 (warning is harmless). `--no-build` runs miss a new migration ("No migrations were found").
- Local SQLite file: `src/OpenNTRIP.Web/opentrip.db` (gitignored). SDK is pinned to 10.0.405 in `global.json`; the machine's default SDK is 11.

## Layout

- web page root is at `src\OpenNTRIP.Web\wwwroot`, style sheet at `src\OpenNTRIP.Web\wwwroot\app.css`
- `src/OpenNTRIP.Core` — protocol logic, no ASP.NET/EF references: `Ntrip/NtripRequestParser`, `Ntrip/NtripResponseWriter`, `Ntrip/Sourcetable`, `Ntrip/GgaParser`, `Casting/NearestBaseSelector`. Put protocol rules here and cover them with unit tests.
- `src/OpenNTRIP.Web/Program.cs` — composition root: Blazor Server, EF Core SQLite, Kestrel 443 (LettuceEncrypt) + 80 (ACME), `NtripCasterService` hosted service.
- `src/OpenNTRIP.Web/Services/NtripCasterService.cs` — `BackgroundService` owning the raw `TcpListener` on 2101 and all NTRIP connection handling.
- `src/OpenNTRIP.Web/Services/MountPointAuthenticator.cs` + `MountPointPasswords.cs` — mount point lookup, password hashing/verification. Every mount point has its own password; there is no global fallback. Auth failures return an operator-facing `Message` naming the received password.
- `src/OpenNTRIP.Web/Services/DiagnosticLog.cs` — bounded in-memory ring buffer (500 entries) of NTRIP connection events, rendered on the Home page (`/`, panel "Connection diagnostics"). Entries carry failure reasons, the received Basic username/password in plain text, and the raw request header block. Keep them in memory only: never pass passwords to `ILogger`, disk, or the NTRIP wire.
- `src/OpenNTRIP.Web/Services/CasterRegistry.cs` — in-memory live sessions for the map; nothing here is persisted.
- `src/OpenNTRIP.Web/Services/BlockService.cs` — per-IP failed-connection tracking (`Blocking:FailureThreshold`, default 5, in `Blocking:FailureWindowMinutes`, default 10), suspicious-IP list, and persistent block list (`BlockedTargets` table). `AsnLookup.cs` resolves origin ASN, organization/name and announced prefix via ip.guide HTTP best-effort, falling back to Team Cymru DNS (no org name) and then a /24 or /48 fallback. `NtripCasterService` checks `BlockService.Match` on first connect before reading request bytes and drops matching connections without an NTRIP response. Blocked entries store the operator-facing reason; unblocking deletes the row.
- `src/OpenNTRIP.Web/Data/` — `CasterDbContext`, `MountPoint`, `BlockedTarget`, `BlockedTargetSchemaRepair` (runs before `MigrateAsync` to repair BlockedTargets history/schema mismatches from early builds), `Migrations/`.
- `src/OpenNTRIP.Web/Components/Pages/MountPoints.razor` (`/mountpoints`), `Map.razor` (`/map`) and `Block.razor` (`/block`); Leaflet is loaded from unpkg CDN in `App.razor` and driven by `wwwroot/js/casterMap.js`. The Block page offers Block IP, Block ASN/CIDR, Leave, Unblock and a readonly textarea of all blocked targets for iptables/ip6tables. Each Home diagnostics row has a Block button that opens `/block?ip=...&reason=...` with a draft block panel: ip.guide lookup details, editable reason prefilled from the log Message column (password redacted), promote-to-CIDR toggle, and Save block.
- `tests/OpenNTRIP.Tests` — xUnit v2. No HTTP or TCP integration tests exist yet.

## NTRIP behaviour

- NTRIP is handled by a raw TCP listener, not ASP.NET Core middleware or endpoints. Do not route NTRIP through Kestrel or HTTP.
- Direction convention: `POST /<mount>` (NTRIP v2) and `SOURCE <password> <mountpoint>` (NTRIP v1, RTKLIB-style, password on the request line, `Source-Agent`/`STR` headers ignored) = base push; `GET /<mount>` = rover pull; `GET /` = sourcetable. A GET is always treated as a rover pull.
- Version: only an explicit `Ntrip-Version: Ntrip/2.0` header selects v2; everything else is v1. v2 data streams are chunked; v1 uses `ICY 200 OK` followed by raw bytes.
- `HEAD` requests (uptime monitors like UptimeRobot) are accepted by the parser and answered as plain HTTP headers only: `HEAD /` gets `200 OK` with the sourcetable's `Content-Length` and no body, other paths get `404`. They are logged as `DiagnosticSeverity.Info`, call `blocks.RecordSuccess`, and never count as failures.
- Auth: the mount point password protects publishing only (base push POST/SOURCE). The password comes from `Authorization: Basic` (username ignored) or, for `SOURCE` requests, from `NtripRequest.SourcePassword` on the request line; it is verified against the mount point's own hash, and a mount point without a hash rejects all base pushes. Rover pulls (GET) connect with any credentials or completely anonymously; no password check is done. Hashes are PBKDF2 via `MountPointPasswords`; never store or compare plaintext.
- Mount point names are compared ordinal (case-sensitive) everywhere, matching the unique SQLite index.
- `MountPoint.SelectNearestBase` marks a virtual mount point: base pushes are rejected; rover NMEA GGA lines are parsed in `HandleRoverAsync` and the subscription switches to the nearest connected base that has coordinates. GGA lines are parsed for every rover (not just virtual mount points) and update the rover's map position. Base coordinates come from mount point config (`Latitude`/`Longitude`) unless `UseStreamPosition` is set or coordinates are absent, in which case the base position is learned from RTCM 1005/1006 station coordinates in the base stream (`Rtcm3StationPositionParser`), not from rover traffic.
- Base payloads are relayed as raw bytes without de-chunking, so chunk framing sent by a v2 base is forwarded as data.
- Sourcetable has `STR` lines only (no `CAS`/`NET` records), ends with `ENDSOURCETABLE`, lists only mount points with a base currently connected/broadcasting (not merely registered), and `Sourcetable.FormatRecord` strips `;` and newlines from field values.
- Map positions: bases use configured lat/lon, or RTCM 1005/1006 coordinates from the base stream when configured coordinates are unset or `UseStreamPosition` is enabled; rovers appear only after their GGA is parsed (any mount point). The map is admin UI only and must never leak into NTRIP responses or the sourcetable.
- Request header reads time out after 10 seconds (`NtripCasterService.RequestHeaderTimeout`); `NtripRequestParser.ReadWithErrorAsync` returns the raw text received so far plus a failure reason (empty connection, incomplete headers, oversized headers, invalid request line, timeout).
- `CasterRegistry.Changed`, `DiagnosticLog.Changed` and `BlockService.Changed` fire on TCP threads. Blazor subscribers must marshal with `InvokeAsync` and must not call `casterMap.render` before `casterMap.init` has run in `OnAfterRenderAsync`.
- Blazor pages inject `IDbContextFactory<CasterDbContext>` and create short-lived contexts; do not switch to a scoped `DbContext` (circuits are long-lived and EF contexts are not thread-safe).

## TLS / ACME

- LettuceEncrypt 1.3.3, config section `LettuceEncrypt` (`DomainNames`, `EmailAddress`, `AcceptTermsOfService`). `appsettings.json` ships with empty `DomainNames`: the ACME state machine only starts when a non-localhost domain is configured, and Development uses the ASP.NET Core dev certificate.
- Port 80 must remain a plain HTTP listener serving the app pipeline: LettuceEncrypt's startup filter answers `/.well-known/acme-challenge/*` there. Do not add `UseHttpsRedirection` or anything that intercepts that path. TLS-ALPN-01 is also supported on 443.

## Known gaps

- Management UI has no operator login yet; do not expose it publicly.
- No de-chunking of v2 base uploads. Bases that push with GET are not supported (GET is always a rover pull).
- `SOURCE` requests do not auto-register a mount point: the mount point must already exist in the DB.
- Sourcetable omits `CAS`/`NET` records.


# Coding standard

- At every checkpoint, commit to the current git branch with a descriptive message of what changed. Push to origin.