using System.Security.Claims;
using System.Security.Cryptography;
using CounselLink.DirectorIntegration;
using CounselLink.Erp.Resource;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CounselLink.Erp.Auth;

internal sealed class SimpleSessions(Passwords passwords, IMemoryCache cache, AuthoritySettings settings)
{
    private const string Audience = "counsellink-synthetic";
    private readonly SymmetricSecurityKey key = new(RandomNumberGenerator.GetBytes(32));
    private readonly JsonWebTokenHandler tokens = new() { MapInboundClaims = false };
    private readonly object approvalLock = new();

    internal async Task<(string Token, Session Session)?> Login(string? username, string? password, AuthorityData data)
    {
        var alias = AuthorityHost.Alias(username?.Trim() ?? "");
        await using var tx = await data.Begin();
        var account = alias is null ? null : await data.GetAccount(alias);
        var supplied = password is { Length: > 0 and <= 256 } ? password : "";
        var verified = passwords.Verify(account?.PasswordHash, supplied);
        if (account is not { State: "ACTIVE" } || supplied.Length == 0 ||
            verified == PasswordVerificationResult.Failed)
        {
            await data.Audit("login_failed", Guid.NewGuid());
            await tx.CommitAsync();
            return null;
        }

        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var deadline = now.AddHours(8);
        await data.Execute("""
            EXEC auth.CreateAuthoritySession @sid=@sid,@AccountId=@AccountId,@Generation=@Generation,@now=@now,@deadline=@deadline;
            """, new { sid = id, account.AccountId, account.Generation, now, deadline });
        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
            await data.Execute("EXEC auth.RehashCredential @hash=@hash,@AccountId=@AccountId;",
                new { hash = passwords.Hash(supplied), account.AccountId });
        await data.Audit("login_succeeded", Guid.NewGuid(), account.AccountId, id);
        await tx.CommitAsync();
        var session = new Session(id, account.AccountId, deadline, account.Alias, account.StudentId, account.EmployeeId);
        return (Issue(session), session);
    }

    internal string Issue(Session session) => tokens.CreateToken(new SecurityTokenDescriptor
    {
        Issuer = settings.Issuer.AbsoluteUri,
        Audience = Audience,
        Expires = session.DeadlineUtc,
        IssuedAt = DateTime.UtcNow,
        Subject = new ClaimsIdentity([
            new Claim("sub", session.AccountId.ToString("D")),
            new Claim("sid", session.SessionId.ToString("D"))
        ]),
        TokenType = "at+jwt",
        SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
    });

    internal async Task<ErpActor?> Authenticate(string? raw, string audience, AuthorityData data)
    {
        var validated = await Validate(raw);
        if (validated is null || audience is not (AuthorityHost.CounselingAudience or AuthorityHost.ErpAudience))
            return null;
        var (subject, id, expires) = validated.Value;
        await using var tx = await data.Begin();
        var session = await data.GetSession(id);
        var valid = session is not null && session.AccountId == subject && expires > DateTime.UtcNow;
        if (valid)
            await data.Execute("EXEC auth.TouchAuthoritySession @SessionId=@SessionId;", new { SessionId = id });
        await tx.CommitAsync();
        return valid ? new(subject, id, id.ToString("D"), audience, expires,
            session!.Alias, session.StudentId is not null, raw!) : null;
    }

    internal async Task<DirectorBridgeIdentity?> ValidateBridgeSource(string? raw, AuthorityData data)
    {
        var validated = await Validate(raw);
        if (validated is not { } token)
            return null;

        await using var tx = await data.Begin();
        var session = await data.GetSession(token.Session);
        await tx.CommitAsync();
        if (session is not { StudentId: null, EmployeeId: { } employee } ||
            session.AccountId != token.Subject)
            return null;

        var deadline = DateTime.SpecifyKind(session.DeadlineUtc, DateTimeKind.Utc);
        return new(token.Subject, token.Session, employee, token.Expires < deadline ? token.Expires : deadline);
    }

    internal async Task<(Guid Subject, Guid Session, DateTime Expires)?> Validate(string? raw)
    {
        if (raw is null or { Length: > 2048 } || !tokens.CanReadToken(raw))
            return null;
        var validated = await tokens.ValidateTokenAsync(raw, new TokenValidationParameters
        {
            ValidIssuer = settings.Issuer.AbsoluteUri,
            ValidAudience = Audience,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidTypes = ["at+jwt"],
            IssuerSigningKey = key,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.Zero
        });
        if (!validated.IsValid || validated.SecurityToken is not JsonWebToken jwt ||
            !jwt.Audiences.SequenceEqual([Audience], StringComparer.Ordinal) ||
            !Guid.TryParseExact(jwt.Subject, "D", out var subject) ||
            !jwt.TryGetClaim("sid", out var claim) || !Guid.TryParseExact(claim.Value, "D", out var id))
            return null;
        return (subject, id, jwt.ValidTo);
    }

    internal async Task<bool> Confirm(ErpActor actor, Guid previewId, string? password, AuthorityData data)
    {
        if (actor.Student || previewId == Guid.Empty || password is not { Length: > 0 and <= 256 })
            return false;
        await using var tx = await data.Begin();
        var live = await data.GetSession(actor.SessionId);
        var account = live?.AccountId == actor.Subject ? await data.GetAccount(live.Alias) : null;
        if (passwords.Verify(account?.PasswordHash, password) == PasswordVerificationResult.Failed || account is null)
        {
            await tx.CommitAsync();
            return false;
        }

        var approval = await data.One<CommandApproval>("""
            SELECT Operation,Target,Digest FROM clauth.DirectorPreview
            WHERE PreviewId=@previewId AND AccountId=@Account AND SessionId=@Session AND ExpiresUtc>SYSUTCDATETIME();
            """, new { previewId, Account = actor.Subject, Session = actor.SessionId });
        await tx.CommitAsync();
        if (approval is null) return false;
        lock (approvalLock)
            cache.Set(new ApprovalKey(actor.SessionId), approval, TimeSpan.FromMinutes(2));
        return true;
    }

    internal bool Consume(ErpActor actor, string operation, string target, byte[] digest)
    {
        lock (approvalLock)
        {
            var cacheKey = new ApprovalKey(actor.SessionId);
            if (!cache.TryGetValue<CommandApproval>(cacheKey, out var approval) || approval is null ||
                approval.Operation != operation || approval.Target != target ||
                !CryptographicOperations.FixedTimeEquals(approval.Digest, digest))
                return false;
            cache.Remove(cacheKey);
            return true;
        }
    }

    private sealed record ApprovalKey(Guid Session);
    private sealed record CommandApproval(string Operation, string Target, byte[] Digest);
}
