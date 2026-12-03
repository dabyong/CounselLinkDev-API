# Combined host deployment

Build the host as described in the [README](../README.md). From `implementation`, publish with `dotnet publish CounselLink.Hosted/CounselLink.Hosted.csproj -c Release --no-restore -o <staging-output>`. The accepted deployment used a framework-dependent Release build with IIS in-process hosting and .NET and ASP.NET Core 10.0.15.

For an approved synthetic deployment, configure IIS with `ASPNETCORE_ENVIRONMENT=SmartAspSynthetic` and set `HostedSynthetic__ProtectedSettingsPath` to the absolute path of a protected settings file outside the web root. Use the [settings template](../config/settings.example.json) as a field inventory. Supply the approved connection with SQL TLS and certificate validation. Grant the application identity only the access needed to read the settings file. Preserve the existing clinical fingerprint key through an approved rotation and custody process.

The accepted host checks the staging SQL target, synthetic markers, catalog and SQL servicing baseline. This snapshot contains the accepted checkpoint's migration files. A from-scratch database requires the separately reviewed base reconstruction and fictional seed packages. Use those packages only on approved disposable targets. Any future cutover needs its own authorization and coordinated application and database rollback evidence.
