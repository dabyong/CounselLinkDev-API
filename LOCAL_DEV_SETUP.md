# Local development setup — CounselLinkDev API

Follow these steps to get the combined API host running locally with Swagger.

---

## 1. Prerequisites

Install all of the following before cloning:

| Tool | Required version | Notes |
|---|---|---|
| Windows | 10 or 11 | Required by the .NET SDK pin |
| .NET SDK | **10.0.403 exactly** | `global.json` sets `rollForward: disable` — other builds are rejected at startup. Download from https://dotnet.microsoft.com/download/dotnet/10.0 |
| .NET Runtime | **10.0.15** | Included with the SDK above. The host verifies the exact runtime version at startup. |
| SQL Server | 2019 or later (Express is fine) | Only needed if running a local database. For staging, the shared synthetic database is used. |
| Git | Any recent version | |

Verify your SDK after installing:
```powershell
dotnet --version   # must print 10.0.403
```

---

## 2. Clone the repository

```powershell
git clone https://github.com/dabyong/CounselLinkDev-API.git
cd CounselLinkDev-API
git checkout feature/backend/director-sa04
```

---

## 3. Create your secrets folder

Create a folder **outside** the repo — the host enforces that secrets live outside the publish root:

```powershell
New-Item -ItemType Directory -Path C:\CounselLinkSecrets
New-Item -ItemType Directory -Path C:\CounselLinkSecrets\keys
New-Item -ItemType Directory -Path C:\CounselLinkSecrets\tickets
```

The owner will send you a `protected-settings.json` file and three certificate files via DM.
Place all of them in `C:\CounselLinkSecrets\`:

```
C:\CounselLinkSecrets\
  protected-settings.json
  signing.pfx
  encryption.pfx
  signing-public.cer
  keys\          ← leave empty, auto-populated on first run
  tickets\       ← leave empty, auto-populated on first run
```

---

## 4. Restore and build

From the `implementation` folder inside the repo:

```powershell
cd implementation

dotnet restore CL-ERP-API/CounselLink.ERP.API.csproj --locked-mode --configfile NuGet.Config
dotnet restore CounselLink.Hosted/CounselLink.Hosted.csproj --configfile NuGet.Config
dotnet build CounselLink.Hosted/CounselLink.Hosted.csproj -c Release --no-restore
```

A clean build emits one AD0001 analyzer warning — that is expected and documented.

---

## 5. Run the API

Set two environment variables and run. **Do not use `dotnet run` from inside the project folder** — set the variables in your shell session first:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'SmartAspSynthetic'
$env:HostedSynthetic__ProtectedSettingsPath = 'C:\CounselLinkSecrets\protected-settings.json'

cd implementation
dotnet run --project CounselLink.Hosted/CounselLink.Hosted.csproj --no-build -c Release
```

The host starts on the port configured in your settings. Watch the console — startup runs SQL admission checks and will print a clear error if any secret or connection is misconfigured.

---

## 6. Open Swagger

Once the host is running, open a browser and go to:

```
https://localhost:<port>/swagger
```

The sign-in page at `/guidance/sign-in` also shows a direct link to `/swagger/` once you are authenticated.

To authenticate via Swagger: use `POST /api/Auth/UserLogin` with `{ "username": "<alias>", "password": "<alias>" }` — fictional accounts use their username as their password. Copy the `data.accessToken` value and click **Authorize** at the top of Swagger, entering `Bearer <token>`.

---

## 7. Environment variable reference

| Variable | Value |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `SmartAspSynthetic` |
| `HostedSynthetic__ProtectedSettingsPath` | Absolute path to your `protected-settings.json` |

You can also put these in a `.env` file or a `launchSettings.json` — both are gitignored.

---

## 8. Branching rules

- Branch off `feature/backend/director-sa04` for all new work.
- Use `feature/backend/<topic>` for backend features, `fix/backend/<topic>` for fixes, `docs/<topic>` for documentation.
- Do **not** commit `protected-settings.json`, `.pfx`, `.pem`, `.key`, `.cer`, or any `appsettings*.json` — all are gitignored.
- Do **not** apply database migrations or alter schema without the owner's explicit approval.
- Open a PR when ready; the owner reviews and merges.

See [`HANDOFF.md`](../../HANDOFF.md) in the workspace root for the full collaboration contract and PR format.

---

## 9. Project structure

```
CounselLinkDev-API/
  CL-API/                  ← Counseling API (appointments, scheduling, clinical, Director)
  implementation/
    CL-ERP-API/            ← ERP Authority API (identity, enrollment, OIDC)
    CounselLink.Hosted/    ← Combined host — this is what you run
    Shared/                ← Shared hosting utilities (HostedStage, RestrictedRuntime)
  Database/Migrations/     ← SQL migration packages (do not apply without approval)
  pilot/                   ← Guarded SA-01 through SA-04 pilot sources (read reference only)
  docs/                    ← API contract, deployment, phase documentation
  tests/                   ← Verification harness
  config/settings.example.json  ← Field inventory (no real values)
```

---

## Troubleshooting

| Error | Cause | Fix |
|---|---|---|
| `The combined host is restricted to SmartASP synthetic staging` | `ASPNETCORE_ENVIRONMENT` not set | Set to `SmartAspSynthetic` |
| `HostedSynthetic:PasswordPepper requires a protected 32-byte base64 key` | Pepper missing or wrong length | Check `protected-settings.json` — value must be a base64 string of exactly 44 characters |
| `Configure an existing protected path for Authority:KeyDirectory` | `keys\` folder does not exist | Run `New-Item -ItemType Directory C:\CounselLinkSecrets\keys` |
| `DefaultConnection must use the approved SmartASP SQL host` | Wrong SQL server in connection string | Server must be `tcp:sql5080.site4now.net`, database `db_ad0f7f_counsellinkdev` |
| Build fails — SDK version mismatch | Wrong .NET SDK installed | Install exactly 10.0.403 from https://dotnet.microsoft.com/download/dotnet/10.0 |
| AD0001 analyzer warning | Known, documented | Ignore — does not affect the build |
