using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CounselLink.API.Authorization;
using CounselLink.API.Data;
using CounselLink.API.DTOs;
using CounselLink.Hosting;
using Dapper;

namespace CounselLink.API.Repositories;

public sealed class ClinicalCompletionKey
{
    private readonly byte[]? _key;

    public ClinicalCompletionKey(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var loopback = environment.IsEnvironment("Synthetic") && configuration["Phase5D:Enabled"] == "true";
        var hosted = string.Equals(environment.EnvironmentName, HostedStage.Profile, StringComparison.Ordinal) &&
            HostedStage.Enabled(configuration);
        if (!loopback && !hosted) return;
        try
        {
            var bytes = Convert.FromBase64String(configuration["ClinicalCompletion:FingerprintKey"] ?? "");
            if (bytes.Length == 32) _key = bytes;
        }
        catch (FormatException) { }
    }

    internal bool Ready => _key is not null;

    internal byte[] Fingerprint(params string?[] fields)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, new UTF8Encoding(false, true));
        foreach (var field in fields)
        {
            var bytes = field is null ? null : Encoding.UTF8.GetBytes(field);
            writer.Write(bytes?.Length ?? -1);
            if (bytes is not null) writer.Write(bytes);
        }
        return HMACSHA256.HashData(_key!, stream.GetBuffer().AsSpan(0, (int)stream.Length));
    }
}

public sealed class ClinicalCompletionRepository(IDbConnectionFactory factory, ClinicalCompletionKey key)
{
    internal async Task<ClinicalCompletionResult?> CompleteAsync(int id, Guid requestId, ClinicalWritePermit permit,
        ClinicalTimes times, string notes, string outcome, int? referral)
    {
        using var connection = factory.CreateConnection();
        var actor = permit.Actor.Id;
        var sessionType = outcome == "Follow-up" ? 2 : 1;
        var culture = CultureInfo.InvariantCulture;
        var hash = key.Fingerprint("1", id.ToString(culture), actor, times.Date.ToString("yyyy-MM-dd", culture),
            times.Start.ToString("HH:mm:ss", culture), times.End.ToString("HH:mm:ss", culture),
            sessionType.ToString(culture), outcome, referral?.ToString(culture), notes);
        var p = new DynamicParameters();
        p.Add("@AppointmentID", id, DbType.Int32);
        p.Add("@EmployeeID", actor, DbType.AnsiString, size: 7);
        p.Add("@RequestID", requestId, DbType.Guid);
        p.Add("@FingerprintVersion", (byte)1, DbType.Byte);
        p.Add("@RequestFingerprint", hash, DbType.Binary, size: 32);
        p.Add("@SessionDate", times.Date, DbType.Date);
        p.Add("@SessionStartTime", times.Start, DbType.DateTime);
        p.Add("@SessionEndTime", times.End, DbType.DateTime);
        p.Add("@SessionTypeID", sessionType, DbType.Int32);
        p.Add("@GeneralNotes", notes, DbType.AnsiString, size: -1);
        p.Add("@Outcome", outcome, DbType.AnsiString, size: 12);
        p.Add("@SpecialistReferralID", referral, DbType.Int32);
        p.Add("@VerifiedAccountID", permit.Actor.Account, DbType.Guid);
        p.Add("@VerifiedStudentID", permit.Enrollment.IdNumber, DbType.AnsiString, size: 7);
        p.Add("@ScopeYear", new DateTime(permit.Enrollment.StartYear,8,1), DbType.Date);
        p.Add("@ScopeDepartment", permit.Enrollment.DepartmentCode, DbType.AnsiString, size: 10);
        p.Add("@ScopeProgram", permit.Enrollment.ProgramCode, DbType.AnsiString, size: 10);
        p.Add("@ScopeGrade", permit.Enrollment.Grade, DbType.Int32);
        p.Add("@ScopeAsOf",ManagementStore.Day(permit.AsOf),DbType.Date);
        return await connection.QuerySingleAsync<ClinicalCompletionResult>(
            "clauth.CompleteClinicalAppointmentForEffectiveScope",p,commandType:CommandType.StoredProcedure);
    }
}
