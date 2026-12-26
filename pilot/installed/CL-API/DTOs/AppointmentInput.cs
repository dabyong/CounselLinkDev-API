using System.Globalization;
using System.Text;

namespace CounselLink.API.DTOs;

internal static class AppointmentInput
{
    private static readonly Encoding IdEncoding = CodePagesEncodingProvider.Instance.GetEncoding(
        1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    internal static bool CanBindId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 7 || id.Any(char.IsControl))
            return false;
        try { return IdEncoding.GetByteCount(id) <= 7; }
        catch (EncoderFallbackException) { return false; }
    }

    internal static bool TryWallTime(string? input, out DateTime result) =>
        DateTime.TryParseExact(input, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
}
