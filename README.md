# CounselLinkDev API

The cumulative CounselLink API includes the Counseling API in `CL-API`, the reproduced ERP API in `implementation/CL-ERP-API`, and the combined entry point in `implementation/CounselLink.Hosted`. The source revision and path-level SHA-256 inventory are in [the publication manifest](PUBLICATION-MANIFEST.json).

## Build

From `implementation`, use .NET SDK 10.0.403 and run the following commands. The pinned NuGet policy is in `NuGet.Config`.

```powershell
dotnet restore CL-ERP-API/CounselLink.ERP.API.csproj --locked-mode --configfile NuGet.Config
dotnet restore CounselLink.Hosted/CounselLink.Hosted.csproj --configfile NuGet.Config
dotnet build CounselLink.Hosted/CounselLink.Hosted.csproj -c Release --no-restore
```

[API contract](docs/API.md) · [Deployment](docs/Deployment.md) · [Phase 9A closeout](docs/Phase-9A-Closeout.md) · [Institutional turnover](docs/Institutional-Turnover.md)
