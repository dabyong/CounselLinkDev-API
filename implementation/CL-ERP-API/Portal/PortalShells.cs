using System.Text.RegularExpressions;
using CounselLink.Erp.Hosting;

namespace CounselLink.Erp.Portal;

internal static class PortalShells
{
    private const string Flag="Portal:GuidanceShellsEnabled";
    internal static bool Enabled(IConfiguration config) => config[Flag]=="true" &&
        config["Portal:Enabled"]=="true" && config["HostedSynthetic:Profile"] is null;

    internal static void Verify(IConfiguration config)
    {
        if (config[Flag]!="true") return;
        if (!Enabled(config) || HostedStage.Enabled(config))
            throw new InvalidOperationException("Guidance shell candidate is restricted to the local protected portal.");
        var erp=DirectoryFor(config,false);
        var student=DirectoryFor(config,true);
        if (string.Equals(erp,student,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Separate Guidance shell build directories are required.");
        VerifyBuild(erp,"/guidance/erp/");
        VerifyBuild(student,"/guidance/student/");
    }

    private static void VerifyBuild(string root,string basePath)
    {
        var index=SafeFile(root,"index.html");
        if (index is null || new FileInfo(index).Length>65536 ||
            !File.ReadAllText(index).Contains("<base href=\""+basePath+"\">",StringComparison.Ordinal) ||
            !Directory.EnumerateFiles(root,"main*.js").Any(file=>Artifact(Path.GetFileName(file)) && SafeFile(root,Path.GetFileName(file)) is not null))
            throw new InvalidOperationException("Expected Guidance shell build artifacts and base path are required.");
    }

    private static string DirectoryFor(IConfiguration config,bool student)
    {
        var path=config[student ? "Portal:StudentShellDirectory" : "Portal:ErpShellDirectory"];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new InvalidOperationException("Dedicated absolute Guidance shell build directory required.");
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        // Refuse directory junctions/symlinks throughout the configured path.
        for (DirectoryInfo? part=new(root);part is not null;part=part.Parent)
            if (part.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("Guidance shell build directory must not be a reparse point.");
        return root;
    }

    private static string? SafeFile(string root,string name)
    {
        if (name.Length is <1 or >180 || name.Contains("..",StringComparison.Ordinal) ||
            !Regex.IsMatch(name,@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z",RegexOptions.CultureInvariant)) return null;
        var path=Path.Combine(root,name);
        return File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ? path : null;
    }

    internal static IResult Index(HttpContext http,bool student)
    {
        var config=http.RequestServices.GetRequiredService<IConfiguration>();
        if (!Enabled(config)) return Results.NotFound();
        var file=SafeFile(DirectoryFor(config,student),"index.html");
        if (file is null) return Results.NotFound();
        // Angular injects component styles. No inline scripts, external origins, frames or unsafe-eval.
        http.Response.Headers.ContentSecurityPolicy="default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self'; connect-src 'self'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
        http.Response.Headers.CacheControl="no-store";
        return Results.File(file,"text/html; charset=utf-8");
    }

    // Hash-named CLI artifacts from the separate shell build, not arbitrary JavaScript files.
    private static bool Artifact(string name) => Regex.IsMatch(name,
        @"\A(main|runtime|polyfills|vendor|styles)(-es[0-9]+)?\.[a-f0-9]{8,64}\.(js|css)\z",RegexOptions.CultureInvariant);

    internal static IResult Asset(HttpContext http,bool student,string asset)
    {
        var config=http.RequestServices.GetRequiredService<IConfiguration>();
        if (!Enabled(config) || http.Request.QueryString.HasValue) return Results.NotFound();
        // The ERP also serves the exact blank institutional form used by local PDF generation.
        if (!student && asset=="EOMS-FM-GCC-308.pdf")
        {
            var template=SafeFile(DirectoryFor(config,false),asset);
            if (template is null) return Results.NotFound();
            http.Response.Headers.XContentTypeOptions="nosniff";
            return Results.File(template,"application/pdf");
        }
        if (!student && asset=="USLHeader3.png")
        {
            var logo=SafeFile(DirectoryFor(config,false),asset);
            return logo is null ? Results.NotFound() : Results.File(logo,"image/png");
        }
        // Only top-level built JavaScript and CSS. No source maps, HTML, config, uploads, or arbitrary files.
        var mime=Path.GetExtension(asset) switch { ".js"=>"application/javascript", ".css"=>"text/css", _=>null };
        if (mime is null || !Artifact(asset)) return Results.NotFound();
        var file=SafeFile(DirectoryFor(config,student),asset);
        return file is null ? Results.NotFound() : Results.File(file,mime);
    }
}
