# Combined host deployment

Build the host as described in the [README](../README.md). From `implementation`, publish with `dotnet publish CounselLink.Hosted/CounselLink.Hosted.csproj -c Release --no-restore -o <staging-output>`. The accepted deployment used a framework-dependent Release build with IIS in-process hosting and .NET and ASP.NET Core 10.0.15.

For an approved synthetic deployment, configure IIS with `ASPNETCORE_ENVIRONMENT=SmartAspSynthetic` and set `HostedSynthetic__ProtectedSettingsPath` to the absolute path of a protected settings file outside the web root. Use the [settings template](../config/settings.example.json) as a field inventory. Supply the approved connection with SQL TLS and certificate validation. Grant the application identity only the access needed to read the settings file. Preserve the existing clinical fingerprint key through an approved rotation and custody process.

The host checks the staging SQL target, synthetic markers, catalog, fixture digest and SQL servicing baseline. Set `HostedSynthetic.PasswordPepper` to a protected Base64 value encoding 32 random bytes. Preserve the same pepper across deployments so existing password hashes continue to verify. Startup requires the exact synthetic profile and refuses to start without a valid pepper.

The guarded authority operator uses `sync-synthetic-passwords` to assign each fictional alias its username password, preserve account status and revoke existing sessions for changed credentials. Use `verify-synthetic-passwords` to check the stored hashes. A repeat sync should report zero changes. The existing `prepare` command applies the same policy during provisioning. Store neither the pepper nor the protected operator configuration in Git.

This snapshot contains the accepted checkpoint's migration files. A from-scratch database requires the separately reviewed base reconstruction and fictional seed packages. Use those packages only on approved disposable targets. Any future cutover needs its own authorization and coordinated application and database rollback evidence.

The [synthetic calendar correction](Calendar-2026.md) pairs an additive fixture migration with the protected `HostedSynthetic.CalendarProfile` setting. Select `Academic2026` only with the verified version 2 fixture. The legacy `Fixture2031` profile is the default for the original snapshot. Both profiles require their exact fixture digest and receipt.
