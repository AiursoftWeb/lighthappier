# Aiursoft LightHappier

[![MIT licensed](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/aiursoftweb/lighthappier/blob/master/LICENSE)
[![Pipeline stat](https://badge-proxy.aiursoft.com/aiursoft/lighthappier/badges/master/pipeline.svg)](https://gitlab.aiursoft.com/aiursoft/lighthappier/-/pipelines)
[![Test Coverage](https://badge-proxy.aiursoft.com/aiursoft/lighthappier/badges/master/coverage.svg)](https://gitlab.aiursoft.com/aiursoft/lighthappier/-/pipelines)
[![S360 compliance](https://s360.aiursoft.com/badge.svg?project=aiursoft%2Flighthappier)](https://s360.aiursoft.com/SupplyChain?tab=projects&project=aiursoft%2Flighthappier&scope=baseline&ecosystem=all)
[![Man hours](https://manhours.aiursoft.com/r/github.com/aiursoftweb/lighthappier.svg)](https://manhours.aiursoft.com/r/github.com/aiursoftweb/lighthappier.html)
[![Website](https://img.shields.io/website?url=https%3A%2F%2Fhappier-light.aiursoft.com)](https://happier-light.aiursoft.com)
[![Docker](https://img.shields.io/docker/pulls/aiursoft/lighthappier.svg)](https://hub.docker.com/r/aiursoft/lighthappier)

LightHappier is an ultra-lightweight ASP.NET Core web console wrapper around Happier designed for mobile and low-bandwidth connections.

![screenshot](./screenshot.png)

Default user name is `admin@default.com` and default password is `Admin@123456!`. Change the password before exposing the application.

## Overview

### What is LightHappier?

Standard Happier clients download full `/v2/sessions` payloads including multi-megabyte encrypted `agentState` blobs on every refresh, easily reaching tens of megabytes per request over FRP or cellular networks.

LightHappier sits next to the Happier server, unwraps session metadata and recent messages server-side using Happier's X25519 + AES-256-GCM / XSalsa20-Poly1305 wire format, discards `agentState` directly in the stream, and serves a lightweight Vanilla HTML/CSS/JS console with on-demand `@aiursoft/uistack-markdown-ui` GFM rendering:

- **List & organize sessions**: View pinned and recent Happier sessions in ~2 KB instead of ~30 MB (cached by `(sessionId, metadataVersion)`), with live search, pin/unpin, inline rename, and Happier-aligned attention dots (blue while active, green when newly finished and unread).
- **Read recent messages**: Inspect the last N messages of a session with GitHub Flavored Markdown, dual-theme `highlight.js` code blocks, compact inline `file://` reference pills, collapsed tool-call timelines, and one-tap `<options>` reply chips.
- **Send a message**: Queue encrypted user messages via `/v2/sessions/:id/pending` and automatically wake active session runners or resume idle sessions.
- **Switch runtime models live**: Discover provider-published models (`sessionModelsV1`) and hot-switch active session models (e.g. `neon` ↔ `carbon`) over session-scoped Socket.IO `update-metadata` with optimistic concurrency retry and HTTP `PATCH` fallback.
- **Spawn a new session**: Select an online Happier machine, workspace directory, built-in agent backend (`agy`, `codex`, `claude`, `gemini`, `opencode`), and optional initial model over Socket.IO machine RPC.

Co-locate LightHappier on the same host or Docker network as your Happier relay server (`Happier__ServerUrl=http://happier:3005` or `http://127.0.0.1:3005`) so multi-megabyte `agentState` transfers stay on local loopback while client browsers only exchange ~2 KB per refresh:

![LightHappier deployment topology and link bandwidth](./topology.svg)

## Try

Try a running LightHappier [here](https://happier-light.aiursoft.com). Sign in with an authorized company account.

## Install with Docker

Run the installer with the desired port (omit it to choose an available port):

```bash
curl -fsSL https://raw.githubusercontent.com/aiursoftweb/lighthappier/master/install.sh | sudo bash -s -- 8080
```

Installation starts after three seconds; press Ctrl+C to cancel. Then open `http://localhost:8080`.

### apt package filesystem layout

When installed via `apt install aiursoft-lighthappier`, the following paths are created:

| Role | Path | `apt remove` | `apt purge` |
|------|------|:---:|:---:|
| Working directory & binaries | `/usr/share/aiursoft-lighthappier/` | ✓ | ✓ |
| Config file | `/etc/aiursoft-lighthappier/appsettings.json` | | ✓ |
| Runtime data (DB, storage, keys) | `/var/lib/aiursoft-lighthappier/` | | |
| systemd unit | `/lib/systemd/system/aiursoft-lighthappier.service` | ✓ | ✓ |

The config file is a dpkg conffile — kept on `remove`, deleted only on `purge`.
Runtime data under `/var/lib/aiursoft-lighthappier/` is user data and intentionally never removed by dpkg.

## Run manually

Requirements about how to run

1. Install [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Node.js](https://nodejs.org/).
2. Execute `npm ci --prefix src/Aiursoft.LightHappier/wwwroot` and `npm run build --prefix src/Aiursoft.LightHappier/wwwroot` from the repository root to prepare the frontend assets.
3. Execute `dotnet run --project src/Aiursoft.LightHappier/Aiursoft.LightHappier.csproj -- --urls http://localhost:5000` to run the app.
4. Use your browser to view [http://localhost:5000](http://localhost:5000).

## Run in Microsoft Visual Studio

1. Install the requirements described above; the build prepares the frontend assets.
2. Open `Aiursoft.LightHappier.sln`, select `Aiursoft.LightHappier` as the startup project, and press `F5`.

## Run in Docker

First, install Docker [here](https://docs.docker.com/get-docker/).

Then run the following commands in a Linux shell:

```bash
image=aiursoft/lighthappier
appName=lighthappier
sudo docker pull $image
sudo docker run -d --name $appName --restart unless-stopped -p 5000:5000 --mount type=volume,source=$appName-data,target=/data $image
```

That will start a web server at `http://localhost:5000` and you can test the app.

The docker image has the following context:

| Properties  | Value                           |
|-------------|---------------------------------|
| Image       | aiursoft/lighthappier           |
| Ports       | 5000                            |
| Binary path | /app                            |
| Data path   | /data                           |
| Config path | /data/appsettings.json          |

## Usage

Sign in via OIDC (or local account in development) to open the handcrafted LightHappier console at `/`. Administration pages for users, roles, permissions, global settings, and background jobs remain available at `/Dashboard/Index`.

### Permissions and shared session model

LightHappier intentionally delegates conversation storage and ownership to the configured upstream Happier account:

- **`TalkWithHappier`**: The single business permission gating `/api/happier/*` and the `/` console. Every signed-in user granted `TalkWithHappier` views and manages the same shared Happier session pool equally.
- **Happier credentials**: Supply the JSON content of Happier's `access.key` either through environment variable `Happier__AccessKeyJson` or in `/GlobalSettings/Index` (`Happier_AccessKeyJson`, encrypted at rest via ASP.NET Core DataProtection). Point `Happier__ServerUrl` to the internal/loopback Happier relay URL whenever co-located on the same host so large `agentState` payloads never traverse external links.

## Configuration

<a name="configuration-guide"></a>

The defaults run as a standalone application with SQLite, local accounts, local file storage, and no ClickHouse server. Change a setting only after preparing the dependency named in its comment.

The Docker image copies this file to `/data/appsettings.json` on its first start and keeps that copy on later starts. Mount `/data` as a persistent volume. To override a value without editing the file, use an environment variable with double underscores, such as `Storage__Path` or `AppSettings__OIDC__ClientSecret`.

```jsonc
{
  "ConnectionStrings": {
    // True: cache EF Core query results in this process. False: read from the database on every query.
    "AllowCache": "True",

    // Sqlite: use a local database file and no database server. MySql: use an external MySQL server.
    // When changing this value, also replace DefaultConnection with a connection string for that provider.
    "DbType": "Sqlite",
    // With Sqlite, this creates app.db in the process working directory and applies migrations at startup.
    "DefaultConnection": "DataSource=app.db"

    // MySql requires a reachable server, database, user, and password. The application applies migrations at startup.
    // sudo docker run -d --name db -e MYSQL_RANDOM_ROOT_PASSWORD=true -e MYSQL_DATABASE=lighthappier -e MYSQL_USER=lighthappier -e MYSQL_PASSWORD=lighthappier_password -p 3306:3306 hub.aiursoft.com/mysql
    //"DbType": "MySql",
    //"DefaultConnection": "Server=localhost;Database=lighthappier;Uid=lighthappier;Pwd=lighthappier_password;"
  },
  "Storage": {
    // Writable local directory for public Workspace files and token-protected private Vault files.
    // This is not an S3 or MinIO bucket.
    // The Docker image changes /tmp/data to /data; mount /data as a persistent volume in production.
    "Path": "/tmp/data",

    // Optional second hostname for this application's own /download endpoints; this is not an S3 or MinIO URL.
    // Example: set https://files.example.com, point that DNS name to this server, and add this Caddy route:
    // files.example.com {
    //     reverse_proxy 127.0.0.1:5000
    // }
    // Replace 127.0.0.1:5000 with the same upstream used by the web UI. Leave empty to use the UI hostname.
    "PublicOrigin": "",

    // False: verified images and configured media can open on the normal web hostname.
    // True: inline viewing works only through PublicOrigin; the same request on the UI hostname downloads the file.
    // True requires PublicOrigin plus DNS, TLS, and a reverse-proxy route to this same application instance.
    "RequireDedicatedInlineOrigin": false,

    // False: only verified images and SafeInlineMediaExtensions open in the browser; every other file downloads.
    // True: every file type may open through PublicOrigin, and HTML or SVG scripts may run there.
    // True requires RequireDedicatedInlineOrigin=true and a PublicOrigin that receives no application cookies.
    "AllowArbitraryInlineOnDedicatedOrigin": false,

    // File extensions allowed to open after content-signature validation. Empty means no extra audio, video, or SVG.
    // Supported values are mp3, mp4, ogg, svg, wav, and webm. This does not grant upload permission.
    "SafeInlineMediaExtensions": ["svg"],

    // SVG opens only when svg is enabled above and its Workspace path starts with an entry in this list.
    // Example: [ "markdown-images" ]. Empty means every SVG downloads.
    "SafeInlineSvgSubfolders": ["project-logo"],

    // These values are copied into newly issued signed upload tokens; existing tokens keep their old policy.
    "UploadPolicy": {
      // False: a valid signed upload token is enough. True: the uploader must also be signed in to this application.
      "RequireAuthenticatedUser": false,

      // False: preserve spaces in uploaded file names. True: save each space as a hyphen.
      "ReplaceSpacesWithHyphens": false
    }
  },
  "AppSettings": {
    // Local: use built-in accounts and passwords. OIDC: redirect sign-in to an external identity provider.
    // OIDC also requires the OIDC section below and a provider callback URL of https://<web-host>/signin-oidc.
    "AuthProvider": "Local",

    // Empty: assign no automatic role. Otherwise, assign this role to every new local or OIDC user.
    // With Local, create the role first. With OIDC, the application creates it during account synchronization.
    "DefaultRole": "",

    // False: sign-in ends when the browser session closes. True: issue a persistent sign-in cookie.
    "PersistsSignIn": false,

    // This section is used only when AuthProvider is OIDC.
    "OIDC": {
      // Provider discovery base URL. It must be reachable by the application and should use HTTPS in production.
      "Authority": "https://auth.aiursoft.com/application/o/lighthappier",
      // Client identifier created for this application in the OIDC provider.
      "ClientId": "",
      // Client secret created by the provider. Set AppSettings__OIDC__ClientSecret instead of committing a real secret.
      "ClientSecret": "",

      // Claim containing role names. On every login, local roles are replaced by these roles plus DefaultRole.
      "RolePropertyName": "groups",
      // Required claim used as the local username when an OIDC account is first created.
      "UsernamePropertyName": "preferred_username",
      // Required claim copied to the local display name on every login.
      "UserDisplayNamePropertyName": "name",
      // Required unique email claim. The provider must keep it verified, unique, and stable.
      "EmailPropertyName": "email",
      // Required immutable account identifier. Keep this mapped to the standard OIDC sub claim.
      "UserIdentityPropertyName": "sub"
    },

    // This section is used only when AuthProvider is Local.
    "Local": {
      // True: show self-registration and allow new local accounts. False: existing users can sign in, but cannot register.
      "AllowRegister": true,
      // True: require only six characters. False: require eight characters with upper, lower, digit, and symbol.
      "AllowWeakPassword": true
    }
  },
  "Happier": {
    // Base URL of the upstream Happier relay server. Use internal loopback/network on the same host to avoid external bandwidth.
    "ServerUrl": "https://happier.aiursoft.com",
    // Optional full JSON content of Happier access.key. Set Happier__AccessKeyJson via environment variable or Global Settings UI instead of committing secrets.
    "AccessKeyJson": "",
    // Alternative individual credential fields when AccessKeyJson is not supplied.
    "Token": "",
    "MachineKey": "",
    "PublicKey": "",
    "LegacySecret": "",
    // Optional default target machine ID, workspace directory, built-in backend, and permission mode when starting a new session.
    "DefaultMachineId": "",
    "DefaultDirectory": "/home/anduin",
    "DefaultBackend": "agy",
    "DefaultPermissionMode": "yolo"
  },
  "GlobalSettings": {
    // Leave an entry commented to use the database value or built-in default.
    // Uncommenting an entry forces that value and overrides changes made in the administration UI.

    // True: users may change their display nickname. False: only administrators control it.
    // "Allow_User_Adjust_Nickname": "True",
    // Text shown as the brand name in the footer.
    // "BrandName": "Aiursoft",
    // URL opened when a user clicks the footer brand name.
    // "BrandHomeUrl": "https://www.aiursoft.com/",
    // Mainland China ICP license number. Empty hides it.
    // "Icp": "",
    // Application name shown in the web interface.
    // "ProjectName": "Aiursoft LightHappier"
  },
  "Logging": {
    "LogLevel": {
      // Minimum level for application logs. Typical values: Debug, Information, Warning, Error, or None.
      "Default": "Information",
      // Separate minimum level for ASP.NET Core framework logs; Warning reduces routine request noise.
      "Microsoft.AspNetCore": "Warning",
      // Suppress routine EF Core SQL command logs to avoid log I/O bloat under load.
      "Microsoft.EntityFrameworkCore.Database.Command": "Warning"
    },
    "Clickhouse": {
      // False: do not send logs to ClickHouse. True: create TableName at startup and send logs in batches.
      // Before enabling, provide a reachable ClickHouse server and valid credentials in ConnectionString.
      "Enabled": false,
      // ClickHouse host, protocol, port, credentials, and database. Used only when Enabled is true.
      "ConnectionString": "Host=localhost;Protocol=http;Port=8123;User=default;Password=;Database=AspNetCoreLogs",
      // ClickHouse table created and used for application logs when Enabled is true.
      "TableName": "LightHappierLogs"
    }
  },
  // ASP.NET Core Host-header allowlist; this is not a CORS setting.
  // * accepts every hostname. In production, use semicolon-separated names such as example.com;www.example.com.
  "AllowedHosts": "*"
}
```

### Shared settings

- `ConnectionStrings:AllowCache` caches EF Core query results in-process. Choose `Sqlite` for a local file or `MySql` for a prepared external database; change `DefaultConnection` with the provider. Migrations are applied at startup.
- `Storage:Path` is writable local file storage for Workspace and Vault. `PublicOrigin` is an optional second hostname routed to this same application's downloads, not an object-storage endpoint. Dedicated inline viewing requires its own DNS, TLS and reverse-proxy route; arbitrary inline content must use a cookie-free dedicated origin. Media/SVG allowlists constrain inline rendering, not upload permission. Upload token policy changes apply to newly issued tokens.
- `AppSettings:AuthProvider` selects `Local` accounts or `OIDC`. OIDC requires a reachable authority, client settings and the HTTPS `/signin-oidc` callback. Configure role, username, display-name, email and immutable `sub` claims; synchronized OIDC roles and `DefaultRole` govern local membership. `PersistsSignIn` controls persistent cookies. Local registration and password requirements follow `AppSettings:Local`.
- Uncommented `GlobalSettings` values override the database-backed administration UI; commented entries leave its values or built-in defaults in use.
- `Logging:LogLevel` controls application/framework verbosity. `Logging:Clickhouse` is optional application-log export and requires a prepared reachable database when enabled.
- `AllowedHosts` is the ASP.NET Core Host-header allowlist, not CORS. Use the intended public hostnames for a deployment.
- `Happier` configures the upstream Happier relay URL, `access.key` encryption material (`dataKey`, `legacy`, or `plain`), and default machine/directory/backend values used when spawning sessions. If omitted from `appsettings.json` or environment variables, administrators can configure `Happier_ServerUrl` and `Happier_AccessKeyJson` at runtime in `/GlobalSettings/Index`.

## Documentation

The [application configuration](src/Aiursoft.LightHappier/appsettings.json) documents the available settings. The [shared file manifest](ninja.yaml) identifies files maintained across derived applications.

## How to contribute

There are many ways to contribute to the project: logging bugs, submitting pull requests, reporting issues, and creating suggestions.

Even if you have push rights on the repository, you should create a personal fork and create feature branches there when you need them. This keeps the main repository clean and your workflow cruft out of sight.

We're also interested in your feedback on the future of this project. You can submit a suggestion or feature request through the issue tracker. To make this process more effective, we're asking that these include more information to help define them more clearly.

## License

Licensed under the [MIT License](LICENSE).
