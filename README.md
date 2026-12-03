# CounselLinkDev API

Local publication review for the accepted Phase 9A simplified backend. The Counseling API is in `CL-API`, the reproduced ERP API is in `implementation/CL-ERP-API`, and the combined entry point is in `implementation/CounselLink.Hosted`. The accepted source revision and path-level SHA-256 inventory are in [the publication manifest](PUBLICATION-MANIFEST.json).

## Build

From `implementation`, use .NET SDK 10.0.403 and run the following commands. The pinned NuGet policy is in `NuGet.Config`.

```powershell
dotnet restore CL-ERP-API/CounselLink.ERP.API.csproj --locked-mode --configfile NuGet.Config
dotnet restore CounselLink.Hosted/CounselLink.Hosted.csproj --configfile NuGet.Config
dotnet build CounselLink.Hosted/CounselLink.Hosted.csproj -c Release --no-restore
```

[API contract](docs/API.md) · [Deployment](docs/Deployment.md) · [Phase 9A closeout](docs/Phase-9A-Closeout.md) · [Institutional turnover](docs/Institutional-Turnover.md)
