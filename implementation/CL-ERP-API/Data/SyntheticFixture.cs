using System.Globalization;

namespace CounselLink.Erp.Data;

public sealed record SyntheticFixture(
    string Database, string MarkerName, string MarkerValue, string Digest, DateOnly ReferenceDate, int Port,
    int PilotYear = 2030, int ManifestVersion = 1, int FixtureRows = 430, bool UsePhilippineDate = false)
{
    public DateOnly AsOf => UsePhilippineDate ? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)) : ReferenceDate;

    public static SyntheticFixture FromConfiguration(IConfiguration configuration)
    {
        var (database, markerName, markerValue, digest, defaultAsOf) = configuration["Erp:Fixture"] switch
        {
            "Regression2030" => ("CounselLinkERP_Phase3B_Test", "CounselLinkERP.Disposable",
                "0aeb9859-1d9b-4a7f-ab07-ecf2adae80be",
                "CC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5", "2031-02-15"),
            "Dev2026" => ("CounselLinkERP_Dev", "CounselLinkERP.Permanent",
                "f8c17468-0e24-4bea-8393-990264263d33",
                "4D209D3DCF6192A297D86CF84C5B5A45C52AD484F613DD9E7223C3D126F5B8F2", "2027-02-15"),
            _ => throw new InvalidOperationException("Select an approved synthetic ERP fixture.")
        };

        if (!DateOnly.TryParseExact(configuration["Erp:AsOf"] ?? defaultAsOf, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var asOf) || asOf.Year is < 1900 or > 2199)
            throw new InvalidOperationException("Erp:AsOf must be a calendar date in yyyy-MM-dd format within the synthetic calendar range.");

        if (!int.TryParse(configuration["Erp:Port"] ?? "5184", NumberStyles.None,
                CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException("Erp:Port must be between 1 and 65535.");

        return new SyntheticFixture(database, markerName, markerValue, digest, asOf, port);
    }
}
