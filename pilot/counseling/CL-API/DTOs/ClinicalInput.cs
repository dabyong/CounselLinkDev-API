using System.Globalization;
using System.Data.SqlTypes;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace CounselLink.API.DTOs;

internal readonly record struct ClinicalTimes(DateTime Date, DateTime Start, DateTime End);

internal static partial class ClinicalInput
{
    private static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(
        1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
    private static readonly string[] DateTimeFormats = ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"];

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Markup();

    internal static bool CanBindText(string? value)
    {
        if (value is null) return true;
        if (value.Contains('\0')) return false;
        try { return Ansi.GetString(Ansi.GetBytes(value)) == value; }
        catch (EncoderFallbackException) { return false; }
    }

    internal static bool Report(string? value) => CanBindText(value) &&
        !string.IsNullOrWhiteSpace(WebUtility.HtmlDecode(Markup().Replace(value ?? "", "")));

    internal static bool TryTimes(string? date, string? start, string? end,
        string? startTime, string? endTime, bool legacy, out ClinicalTimes times)
    {
        times = default;
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day) &&
            !(legacy && TryDateTime(date, true, out day)))
            return false;
        day = day.Date;
        if (!TryBoundary(day, start, startTime, legacy, out var first) ||
            !TryBoundary(day, end, endTime, legacy, out var last) || last <= first)
            return false;
        times = new ClinicalTimes(day, first, last);
        return true;
    }

    internal static DateTime StandaloneDate(string date, DateTime day) =>
        TryDateTime(date, true, out var actual) ? actual : day;

    private static bool TryBoundary(DateTime day, string? canonical, string? clock, bool legacy, out DateTime value)
    {
        value = default;
        if (canonical is null && clock is null) return false;
        if (canonical is not null && (!TryDateTime(canonical, legacy, out value) || value.Date != day))
            return false;
        if (clock is null) return true;
        if (!TryDateTime(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T" + clock,
                legacy, out var legacyValue, allowOffset: false))
            return false;
        if (canonical is not null && value != legacyValue) return false;
        value = legacyValue;
        return true;
    }

    private static bool TryDateTime(string? input, bool legacy, out DateTime value, bool allowOffset = true)
    {
        if (allowOffset && input is not null)
        {
            if (input.EndsWith("+08:00", StringComparison.Ordinal)) input = input[..^6];
            else if (legacy && input.EndsWith('Z')) input = input[..^1];
        }
        if (!DateTime.TryParseExact(input, legacy ? DateTimeFormats : [DateTimeFormats[0]],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out value) ||
            value < SqlDateTime.MinValue.Value || value > SqlDateTime.MaxValue.Value)
            return false;
        return new SqlDateTime(value).Value == value;
    }
}
