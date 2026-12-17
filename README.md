# aspAuth

An OAuth2/OIDC identity server and its admin app, sharing one PostgreSQL database. A hobby project that the
author's small apps sign in with, and a place to learn how the protocols work. Live at `id.logout.work` and `user.logout.work`.

The OIDC server is our own code (authorization code + PKCE, refresh tokens, RP-initiated logout); it replaced
Duende IdentityServer and keeps its tables and endpoints, so existing clients didn't notice.

For the details (data model rules, protocol compatibility, UI conventions, gotchas) see [AGENTS.md](AGENTS.md).

## Projects

| Project | What |
|---|---|
| `Id.Server` | The ID server: ASP.NET Core Identity UI (passwords, Google + Microsoft logins, TOTP 2FA with QR code, passkeys) and the OIDC endpoints. |
| `Id.Admin` | Admin app: users, roles, OAuth clients. ASP.NET Core API + Lit/TypeScript client. Signs in through Id.Server. |
| `Id.Lib` | Shared entities, `IdDbContext` and all migrations, Data Protection, sessions, telemetry, the shared UI shell. |
| `Id.Tests` | xunit v3 + Testcontainers (real Postgres). |
| `old/` | The former Duende-based projects, for reference only. |

## Features worth knowing

- **Passkeys** via Identity schema version 3 ([docs](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys/)).
- **Server-side sessions.** The login cookie holds only a key; signing out a session works at once.
- **Devices page** (`/Identity/Account/Manage/Devices`): each browser session with its apps' refresh tokens,
  browser and OS (User-Agent plus client hints), IP location and network (DB-IP Lite, offline), and the raw details.
  A new login in the same browser replaces that browser's old session.

## Run locally

Secrets live in user-secrets (or env vars), never in `appsettings.json`: `ConnectionStrings:AuthDb`,
`Authentication:Google:*`, `Authentication:EntraId:*`, `Email:*`.

```bash
dotnet build Id.slnx

# ID server on http://localhost:5095
Id.Server/geoip/download.sh        # optional: IP location databases for the Devices page
cd Id.Server && dotnet run

# Admin app on http://localhost:5057
cd Id.Admin/client && npm ci && npm run build
dotnet run --project Id.Admin/server

# Tests (need Docker, or podman with its socket)
dotnet test --project Id.Tests
# podman: DOCKER_HOST=unix://$XDG_RUNTIME_DIR/podman/podman.sock TESTCONTAINERS_RYUK_DISABLED=true dotnet test --project Id.Tests
```

## Migrations

All migrations are in `Id.Lib/Migrations`; nothing migrates automatically.

```bash
dotnet tool update --global dotnet-ef
dotnet ef migrations add <Name> --project Id.Lib -o Migrations
ConnectionStrings__AuthDb="..." dotnet ef database update --project Id.Lib
```

## Containers

CI (`.forgejo/workflows`) builds both images on push to `main` and pushes them to `dev.logout.work/empire/{aspauth,useradmin}`.
Locally, from the repo root:

```bash
podman build -f Id.Server/Containerfile --tag localhost/aspauth:latest .
podman build -f Id.Admin/Containerfile --tag localhost/useradmin:latest .
```

The Id.Server image includes the DB-IP Lite databases (about 60 MB compressed in one layer), so the registry's
proxy must accept large request bodies.

## Known gaps in Id.Server OIDC (deal with later)

- **Reference access tokens are ignored.** The server never reads `Client.AccessTokenType`. A client set to `Reference` (1) silently gets a JWT access token. Fix: refuse those clients (fail closed, like `RequireDPoP`) until we support introspection. Before cutover, check that no client in prod has `AccessTokenType = 1`.
- Not yet supported: client_credentials, consent screen, front/back-channel logout, introspection/revocation.

IP geolocation by [DB-IP](https://db-ip.com) (CC BY 4.0).
