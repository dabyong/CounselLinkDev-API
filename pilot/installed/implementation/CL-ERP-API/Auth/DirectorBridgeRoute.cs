namespace CounselLink.DirectorIntegration;

internal static class DirectorBridgeRoute
{
    private const string Prefix = "/guidance/api/counseling/api/director/v1/";

    // Only read operations and the existing command preview cross the proxy.
    // Protected-origin confirmation and commit are handled together there.
    private static readonly HashSet<string> Reads = new(StringComparer.Ordinal)
    {
        "dashboard/filter-options",
        "employee-search",
        "responsibilities",
        "active-cases",
        "confirmed-transfer-destinations",
        "confirmed-transfers"
    };

    private static readonly HashSet<string> Posts = new(StringComparer.Ordinal)
    {
        "dashboard/report",
        "previews"
    };

    internal static string? UpstreamPath(string method, string route)
    {
        if (method == "GET" && Reads.Contains(route) || method == "POST" && Posts.Contains(route))
            return Prefix + route;
        return null;
    }
}
