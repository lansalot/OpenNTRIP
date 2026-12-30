# Docker deployment

Container image: chiseled Ubuntu 24.04 runtime (`10.0-noble-chiseled-extra`), no shell/package
manager, runs as non-root uid/gid `1002`. Runs on Ubuntu 22.04.5 LTS hosts (Docker Engine +
Compose v2.24 or newer).

## Quick start

The build context is the repository root. Run from a full checkout (or copy of the repo) where
`Dockerfile`, `docker-compose.yml`, `global.json`, and `src/` are all present — copying only the
deployment files to the server produces an empty build context.

1. Copy `.env.example` to `.env` and set your interfaces/ports (see table below).
2. Build and start:

   ```bash
   docker compose up -d --build
   ```

3. Open the admin UI on `https://<tailscale-ip>:8443` (or your configured address/port).

SQLite DB and LettuceEncrypt certificate data persist in the `opentrip-data` named volume
(`/data`). Back it up with `docker run --rm -v opentrip_opentrip-data:/data -v "$PWD":/backup alpine tar czf /backup/opentrip-data.tgz -C /data .`.

## Configuration

Compose uses host networking so interface names resolve to the host NICs and the app binds them
directly. There are no published Docker ports; the bind address itself controls exposure.

| Variable | Default (compose) | Meaning |
| --- | --- | --- |
| `Ntrip__Address` | `*` | Caster bind: interface name (`enp0s6`), IP, or `*` |
| `Ntrip__Port` | `2101` | Caster TCP port |
| `Management__HttpsAddress` | `127.0.0.1` | Admin HTTPS bind: interface (`tailscale0`), IP, or `*` |
| `Management__HttpsPort` | `8443` | Admin HTTPS port |
| `Management__HttpAddress` | `127.0.0.1` | ACME/HTTP bind: interface, IP, or `*` |
| `Management__HttpPort` | `8080` | ACME HTTP port |
| `LettuceEncrypt__AcceptTermsOfService` | unset | `true` to enable Let's Encrypt |
| `LettuceEncrypt__EmailAddress` | unset | ACME account email |
| `LettuceEncrypt__DomainNames__0` | unset | Public hostname for the certificate |
| `App__Password` | unset | Password for admin interface sign-in |

NTRIP clients connect to `<host-nic-ip>:<Ntrip__Port>` (default `2101`). The management UI and
connection diagnostics are only served on the web bind interface.

### Ports below 1024

The container is non-root and has all capabilities dropped, so it cannot bind ports `< 1024`
under host networking (host default `net.ipv4.ip_unprivileged_port_start=1024`). Options:

- Keep `8443`/`8080` (default), or
- On the host allow low ports, then set `443`/`80` in `.env`:

  ```bash
  echo 'net.ipv4.ip_unprivileged_port_start=80' | sudo tee /etc/sysctl.d/99-opentrip.conf
  sudo sysctl --system
  ```

### Let's Encrypt / ACME

Let's Encrypt HTTP-01 validation needs the ACME HTTP port (normally `80`) reachable from the
internet on the configured domain. If the admin UI must stay on `tailscale0`, set
`Ntrip__Address` and `Management__HttpAddress`/`Management__HttpsAddress` independently — e.g.
`Management__HttpAddress=enp0s6` with port `80` for validation and HTTPS on
`Management__HttpsAddress=tailscale0`. Tailnet-only access with a publicly trusted cert can
alternatively use `tailscale cert` outside LettuceEncrypt.

## Hardening applied

- Chiseled runtime image: no shell, no package manager, no debug tooling.
- Non-root user (`1002:1002`), `read_only: true` root filesystem, only `/data` writable,
  `noexec,nosuid,nodev` `/tmp` tmpfs.
- `cap_drop: [ALL]`, `no-new-privileges:true`, `DOTNET_EnableDiagnostics=0`, bounded pids/memory/logs.
- No `ports:`, no Docker socket, no privileged mode; network exposure comes only from the
  configured bind interfaces.
- Secrets (`.env`, local DBs, cert files) excluded from the build context via `.dockerignore`.
- Host firewall should still default-deny inbound; bind addresses are defense in depth.

## Notes

- The container must see the configured interface at startup. If `tailscale0`/`enp0s6` is not up
  yet, the caster retries binding every 5 s; if Kestrel cannot resolve an interface the process
  exits and `restart: unless-stopped` retries (ensure Tailscale starts first, e.g. via a systemd
  drop-in ordering or boot-time restart).
- `Management__HttpsAddress=tailscale0` on a host without Tailscale fails resolution at startup.
  Use `*` only when you intend to expose the admin UI on all interfaces.
- The management UI requires `App__Password` sign-in, but keep it on a private interface such as
  `tailscale0` or `127.0.0.1`.
