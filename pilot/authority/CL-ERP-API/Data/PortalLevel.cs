namespace CounselLink.Erp.Data;

internal static class PortalLevel
{
    // 50 and 20 match consumer branch checks. 10 and 15 are local display values.
    public static int DisplayCode(string level) => level switch
    {
        "COLLEGE" => 50,
        "SHS" => 20,
        "JHS" => 15,
        "ELEM" => 10,
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };
}
