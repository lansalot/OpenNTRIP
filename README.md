# OpenNTRIP

**OpenNTRIP** is a lightweight, open-source **NTRIP caster** built on .NET 10. It accepts GNSS correction streams from base stations and relays them to rovers over TCP port 2101. A Blazor Server management UI (HTTPS on port 443) provides live connection diagnostics, mount-point administration, and a real-time map of connected bases and rovers.

---

## Architecture at a glance

```
┌────────────────────────────────────────────────────────────────────┐
│                        OpenNTRIP caster                            │
│  ┌──────────────────────┐    ┌──────────────────────────────────┐  │
│  │  NTRIP TCP :2101     │    │  Management UI (Blazor Server)   │  │
│  │  ┌────────────────┐  │    │  ┌────────────────────────────┐  │  │
│  │  │ Raw TcpListener│  │    │  │ /              Home        │  │  │
│  │  │ (not Kestrel)  │  │    │  │ /mountpoints     Admin     │  │  │
│  │  └────────────────┘  │    │  │ /map             Live map  │  │  │
│  └──────────┬───────────┘    │  └────────────────────────────┘  │  │
│             │                └───────────────┬──────────────────┘  │
│             │                        ┌──────┴──────┐               │
│             ▼                        ▼             ▼               │
│  ┌────────────────────┐    ┌─────────────────┐ ┌──────────────┐    │
│  │ CasterRegistry     │    │ DiagnosticLog   │ │ SQLite +     │    │
│  │ (live sessions)    │    │ (500 entries)   │ │ EF Core      │    │
│  └────────────────────┘    └─────────────────┘ └──────────────┘    │
└────────────────────────────────────────────────────────────────────┘
```

- **NTRIP protocol** runs on a dedicated raw `TcpListener` (port 2101), **not** through ASP.NET Core middleware.
- **Management UI** is a separate Blazor Server application served by Kestrel on ports 80/443 with Let's Encrypt (LettuceEncrypt).
- **Storage**: SQLite database for mount-point registration; live sessions and diagnostics are in-memory only.
- **Map**: Leaflet (via unpkg CDN) renders in the admin UI; positions come from configured coordinates or RTCM 1005/1006 station coordinates in the base stream.

---

## NTRIP protocol support

| Direction | Request | Purpose | Auth |
|-----------|---------|---------|------|
| Base → Caster | `POST /MOUNTPOINT` (NTRIP v2) | Push corrections | `Authorization: Basic` (username ignored) |
| Base → Caster | `SOURCE <password> MOUNTPOINT` (NTRIP v1 / RTKLIB) | Push corrections | Password on request line |
| Rover → Caster | `GET /MOUNTPOINT` | Pull corrections | None required (anonymous allowed) |
| Any → Caster | `GET /` | Sourcetable | None |

- **Version detection**: Only an explicit `Ntrip-Version: Ntrip/2.0` header selects v2 (chunked transfer). Everything else is v1 (`ICY 200 OK` + raw bytes).
- **Authentication**: Per-mount-point password (PBKDF2 hash). Protects **base pushes only**. Rover pulls are always anonymous.
- **Mount points** are case-sensitive (ordinal comparison).
- **Virtual mount points** (`SelectNearestBase=true`): reject base pushes; rovers sending NMEA GGA are routed to the nearest connected base with coordinates.
- **Stream position** (`UseStreamPosition=true`): base location is learned from RTCM 1005/1006 in the stream, overriding configured lat/lon.
- **Sourcetable**: Lists only mount points with an **active base** connected. STR records only (no CAS/NET).

---

## Features

| Feature | Description |
|---------|-------------|
| **NTRIP v1 & v2** | Handles both `SOURCE` (RTKLIB) and `POST` base pushes; chunked v2 relay without de-chunking |
| **Per-mount passwords** | PBKDF2-hashed; no global fallback; passwords never logged to disk or ILogger |
| **Virtual mount points** | Nearest-base routing driven by rover NMEA GGA |
| **Stream position** | Learns base coordinates from RTCM 1005/1006 on the fly |
| **Live diagnostics** | In-memory ring buffer (500 entries) with raw headers, passwords, failure reasons |
| **Management UI** | Blazor Server: mount-point CRUD, CSV bulk import, connection log, interactive map |
| **Let's Encrypt / ACME** | LettuceEncrypt 1.3.3; HTTP-01 on port 80, TLS-ALPN-01 on 443 |
| **Hardened Docker** | Chiseled Ubuntu runtime, non-root (uid 1002), read-only FS, dropped capabilities |
| **Host networking** | Binds directly to host NICs (e.g., `tailscale0`, `enp0s6`) for precise exposure control |

---

## Quick start (Docker)

```bash
# 1. Clone and enter the repo
git clone https://github.com/your-org/OpenNTRIP.git
cd OpenNTRIP

# 2. Copy the example environment and edit it
cp .env.example .env
# Edit .env: set your interface names, ports, App__Password, and optionally LettuceEncrypt settings

# 3. Build and start
docker compose up -d --build

# 4. Open the management UI
# Default: https://<tailscale-ip>:8443  (or your Management__HttpsAddress:Management__HttpsPort)
```

### Key environment variables (`.env`)

| Variable | Default | Purpose |
|----------|---------|---------|
| `Ntrip__Address` | `*` | NTRIP caster bind interface (e.g., `enp0s6`, `tailscale0`, `*`) |
| `Ntrip__Port` | `2101` | NTRIP TCP port |
| `Management__HttpsAddress` | `127.0.0.1` | Admin HTTPS bind interface |
| `Management__HttpsPort` | `8443` | Admin HTTPS port |
| `Management__HttpAddress` | `127.0.0.1` | ACME HTTP bind interface |
| `Management__HttpPort` | `8080` | ACME HTTP port |
| `App__Password` | *(required)* | Management UI sign-in password (default is change-me) |
| `LettuceEncrypt__AcceptTermsOfService` | unset | Set `true` to enable Let's Encrypt |
| `LettuceEncrypt__EmailAddress` | unset | ACME account email |
| `LettuceEncrypt__DomainNames__0` | unset | Public hostname for the certificate |
| `LettuceEncrypt__PersistDirectory` | `/data/lettuceencrypt` | Certificate storage (on persistent volume) |
| `Ntfy__Topic` | unset | ntfy.sh topic for hammering-IP alerts (unset disables) |
| `Ntfy__Server` | `https://ntfy.sh` | Optional ntfy server base URL |

> **Ports < 1024**: The container runs as non-root (uid 1002) with all capabilities dropped. To bind 443/80, either keep defaults (8443/8080) or on the host run:
> ```bash
> echo 'net.ipv4.ip_unprivileged_port_start=80' | sudo tee /etc/sysctl.d/99-opentrip.conf
> sudo sysctl --system
> ```

### Volumes & backups

- SQLite DB and ACME data persist in the named volume `opentrip-data` (`/data` inside the container).
- Backup:
  ```bash
  docker run --rm -v opentrip_opentrip-data:/data -v "$PWD":/backup alpine \
    tar czf /backup/opentrip-data.tgz -C /data .
  ```

---

## Local development (no Docker)

### Prerequisites

- .NET SDK 10.0.405 (pinned in `global.json`; the machine default may be 11)
- SQLite (no separate install needed; EF Core uses a local file)

### Run

```bash
# From the repo root
dotnet run --project src/OpenNTRIP.Web
```

The app binds **real ports** 443, 80, and 2101 because `Program.cs` calls `Kestrel.ListenAnyIP` explicitly. Override per run with environment variables:

```bash
# PowerShell
$env:Management__HttpsPort = 8443
$env:Management__HttpPort  = 8080
$env:Ntrip__Port           = 2101
$env:ConnectionStrings__Caster = "Data Source=opentrip.db"
dotnet run --project src/OpenNTRIP.Web
```

In Development the ASP.NET Core dev certificate is used for HTTPS; LettuceEncrypt only activates when a non-localhost domain is configured.

### Commands

| Task | Command |
|------|---------|
| Build | `dotnet build OpenNTRIP.sln` |
| Test | `dotnet test OpenNTRIP.sln` |
| Single test | `dotnet test tests/OpenNTRIP.Tests --filter "FullyQualifiedName~GgaParserTests"` |
| Add migration | `dotnet ef migrations add <Name> --project src/OpenNTRIP.Web --output-dir Data/Migrations` |

> The app runs `Database.MigrateAsync()` at startup; no `dotnet ef database update` needed.

---

## Management UI

All pages require sign-in (cookie auth, 30-day sliding expiration). The password is set via `App__Password`.

| Page | Path | Purpose |
|------|------|---------|
| Home | `/` | Live connection diagnostics (500-entry ring buffer). Shows raw request headers, received passwords, failure reasons. |
| Mount Points | `/mountpoints` | Register/edit/delete mount points. CSV bulk import. Set coordinates, virtual/stream-position modes, passwords. |
| Map | `/map` | Leaflet map of registered mount points (blue), active bases (green), and rovers (orange). Rover positions appear after NMEA GGA is parsed. |

### Mount-point fields

| Field | Meaning |
|-------|---------|
| **Name** | Case-sensitive mount-point path (e.g., `BASE1`). Used by NTRIP clients. |
| **Password** | Required for base pushes. Stored as PBKDF2 hash. |
| **Latitude / Longitude** | Configured base coordinates (used for map and nearest-base routing). Ignored if `UseStreamPosition` is enabled. |
| **Virtual (SelectNearestBase)** | This mount point accepts **no base push**. Rovers sending GGA are routed to the nearest connected base with coordinates. |
| **Use stream position** | Base location is learned from RTCM 1005/1006 in the stream. Overrides configured coordinates. |
| **Format / Identifier / Country / Region / City** | Metadata emitted in the sourcetable (STR records). |

### CSV import format

```csv
Name,Password,Latitude,Longitude,SelectNearestBase,UseStreamPosition,Format,Identifier,Country,Region,City
BASE1,secret123,51.5074,-0.1278,false,false,RTCM 3.3,ID1,GBR,,London
VIRTUAL1,secret456,,,true,false,RTCM 3.3,,,,
STREAM1,secret789,,,,true,RTCM 3.3,,,,
```

---

## NTRIP client configuration

### Base station (publisher)

- **Protocol**: NTRIP v1 (`SOURCE`) or v2 (`POST`)
- **Host**: Your caster's IP or hostname (the interface bound to `Ntrip__Address`)
- **Port**: `2101` (or `Ntrip__Port`)
- **Mount point**: Exact name registered in the UI (case-sensitive)
- **Password**: The mount-point password
- **User-Agent / Source-Agent**: Optional; shown in diagnostics

**RTKLIB / str2str example (NTRIP v1):**
```bash
str2str -in serial://ttyUSB0:115200#ubx -out ntrip://:password@host:2101/MOUNTPOINT
```

**NTRIP v2 (generic):**
```
POST /MOUNTPOINT HTTP/1.1
Host: host:2101
Ntrip-Version: Ntrip/2.0
Authorization: Basic base64(anyuser:password)
User-Agent: MyBase/1.0
Content-Type: application/octet-stream
Transfer-Encoding: chunked
```

### Rover (subscriber)

- **Protocol**: NTRIP v1 or v2 (`GET`)
- **Host / Port / Mount point**: Same as above
- **Authentication**: **None required**. Rover pulls work anonymously.
- **NMEA GGA**: Send GGA sentences upstream (e.g., via serial-to-TCP) so virtual mount points can route to the nearest base and the map shows the rover position.

---

## Security considerations

- **No operator auth by default** — the management UI is only as protected as its network exposure. Always bind `Management__HttpsAddress` to a private interface (`tailscale0`, `127.0.0.1`, or a VPN NIC). Do not expose it publicly without additional auth layers.
- **Passwords in diagnostics** — The Home page shows received Basic-auth passwords in plain text for troubleshooting. This data is **in-memory only** (never written to disk, ILogger, or the NTRIP wire). Do not share screenshots of the diagnostics panel.
- **LettuceEncrypt** — ACME account keys and certificates persist under `LettuceEncrypt__PersistDirectory` (the `/data` volume in Docker). Ensure the volume is backed up.
- **TLS** — NTRIP traffic on port 2101 is **plain TCP** (no TLS). If you need encryption, run the caster behind a TLS-terminating proxy (e.g., stunnel, Traefik) or a VPN (Tailscale, WireGuard).
- **Container hardening** — The Docker image uses a chiseled runtime, non-root user, read-only root FS, dropped capabilities, and bounded resources.

---

## Project layout

```
OpenNTRIP/
├── src/
│   ├── OpenNTRIP.Core/           # Protocol logic (no ASP.NET/EF refs)
│   │   ├── Ntrip/
│   │   │   ├── NtripRequestParser.cs
│   │   │   ├── NtripResponseWriter.cs
│   │   │   ├── Sourcetable.cs
│   │   │   ├── GgaParser.cs
│   │   │   └── Rtcm3StationPositionParser.cs
│   │   └── Casting/
│   │       └── NearestBaseSelector.cs
│   └── OpenNTRIP.Web/            # Blazor Server + hosted NTRIP service
│       ├── Components/Pages/     # Home, MountPoints, Map, Login
│       ├── Data/                 # CasterDbContext, MountPoint, Migrations
│       ├── Services/
│       │   ├── NtripCasterService.cs      # TcpListener + connection handling
│       │   ├── MountPointAuthenticator.cs
│       │   ├── MountPointPasswords.cs     # PBKDF2 hashing
│       │   ├── DiagnosticLog.cs           # Ring buffer (500 entries)
│       │   ├── CasterRegistry.cs          # Live sessions for map
│       │   └── AppAuthService.cs          # Management UI password
│       ├── wwwroot/              # app.css, js/casterMap.js
│       └── Program.cs            # Composition root (Kestrel, LettuceEncrypt, DI)
├── tests/
│   └── OpenNTRIP.Tests/          # xUnit v2 (Core only: parser, selector, GGA, etc.)
├── docker-compose.yml
├── Dockerfile
├── DOCKER.md
├── examplebases.csv
├── global.json                   # SDK 10.0.405
└── OpenNTRIP.sln
```

---

## Testing

- Unit tests cover `OpenNTRIP.Core` only (parsers, sourcetable, nearest-base selector, GGA, RTCM station position).
- Run: `dotnet test OpenNTRIP.sln`
- No HTTP or TCP integration tests exist yet.

---

## Known limitations

- Management UI has **no operator login beyond the single password**; do not expose publicly.
- **No de-chunking** of v2 base uploads; chunk framing is relayed as data.
- **Bases pushing with GET are not supported** (GET is always treated as a rover pull).
- `SOURCE` requests **do not auto-register** a mount point; it must exist in the DB.
- Sourcetable omits `CAS`/`NET` records (only `STR` + `ENDSOURCETABLE`).
- No rate limiting or connection quotas on the NTRIP port.

---

## License

MIT — see `LICENSE` (add one if missing).

---

## Contributing

1. Fork the repo
2. Create a feature branch
3. Add tests for new protocol logic in `OpenNTRIP.Core`
4. Run `dotnet build` and `dotnet test`
5. Open a PR

For questions or issues, use the GitHub issue tracker.