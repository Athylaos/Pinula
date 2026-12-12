# Deployment

Pinula runs on my own server: Proxmox with Linux containers (LXC), Docker Compose inside them and a Cloudflare Tunnel in front.

---

## Environments

| Environment | Where it runs | Notes |
|---|---|---|
| Local | `dotnet run` on the developer machine | connects to the staging database |
| Staging | Docker Compose in its own LXC container | own domain, used to check migrations and new versions before production |
| Production | Docker Compose in a separate LXC container | own database volume and image storage |

A separate LXC container runs `cloudflared`. It keeps an outbound tunnel to Cloudflare, and Cloudflare forwards the app and API domains of each environment to the right container over the internal network. No port is opened to the internet, and TLS ends at Cloudflare.

Using the staging database for local development saves setting up data locally, but a wrong migration run from a developer machine changes staging directly. That is one reason migrations are applied by hand.

---

## Docker Compose

Each environment has its own `docker-compose.yml` on the server (not in the repository, because it contains the secrets). Every stack has three services:

| Service | Image | Details |
|---|---|---|
| database | `postgres:16-alpine` | data in a named volume; the port is published only on the internal network, so staging can be reached from a developer machine |
| api | `Pinula.API/Dockerfile` | .NET 10 runtime, port 5000; the image folder is mounted from the host so uploads survive a rebuild |
| web | `Pinula.WASM/Dockerfile` | static Blazor files served by Nginx; unknown paths fall back to `index.html`; `appsettings.json` with the API address is mounted from the host |

### Configuration

The API reads settings from environment variables in the compose file. They are validated on startup, so a missing value stops the API instead of failing later.

| Variable | Purpose |
|---|---|
| `ConnectionStrings__DefaultConnection` | PostgreSQL connection |
| `Jwt__Key`, `Jwt__Issuer`, `Jwt__Audience` | token signing (key at least 32 characters) |
| `Cors__AllowedOrigins__0` | address of the web client |
| `PublicUrls__MediaBaseUrl` | public base URL of images |
| `Resend__ApiKey`, `Resend__FromEmail` | verification emails |
| `DeepL__ApiKey` | translations |
| `ASPNETCORE_ENVIRONMENT` | `Staging` or `Production` (API docs at `/scalar` only outside production) |

The web client is a set of static files and cannot read environment variables, so its API address comes from the mounted `appsettings.json` (`Api:BaseUrl`).

---

## Deploying a new version

A small script connects to the target container over SSH and runs:

```bash
cd <app folder> && git pull origin main && docker compose up -d --build
```

The container pulls `main` with a GitHub deploy key, rebuilds the images and restarts the services.

<!-- TODO(David): chceš deploy skript dát do repa (např. scripts/deploy.sh)? -->

* **Pros:** no container registry, nothing to pay for, only SSH and Docker are needed.
* **Cons:** the build runs on the server and uses its CPU and memory, and there is a short downtime while containers restart.

### Database migrations

Migrations are not applied when the API starts. After a deploy that changes the schema they are applied by hand:

```bash
dotnet ef database update --project Pinula.API --connection "<connection string of the environment>"
```

This keeps an unfinished model change on a developer machine from changing the shared staging database just by starting the API, and makes every schema change a conscious step. The downside is that a forgotten migration breaks the new version until it is applied.

<!-- TODO(David): jak přesně aplikuješ migrace na produkci (odkud, s jakým připojením)? A zálohuješ databázi? -->

---

## CI

`.github/workflows/test.yml` runs on every push and pull request to `main`:

1. install the .NET 10 SDK,
2. `dotnet restore` and `dotnet build -c Release` (the build also reports vulnerable NuGet packages),
3. `dotnet test`, including the PostgreSQL integration tests (GitHub's Ubuntu runners have Docker).

Deployment is not part of CI; it is started by hand.
