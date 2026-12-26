using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace CounselLink.DirectorIntegration;

// This credential is for the internal exchange only. It is not an API access token.
internal sealed record DirectorBridgeIdentity(Guid Account, Guid LegacySession, string Employee,
    DateTimeOffset SessionExpires);

internal sealed record DirectorBridgeClaims(string Issuer, string Audience, Guid Id,
    long IssuedAt, long Expires, DirectorBridgeIdentity Identity);

internal static class DirectorBridgeAssertion
{
    internal const string Issuer = "counsellink:legacy-erp:4900";
    internal const string Audience = "counsellink:protected-director:session-exchange";
    internal const int LifetimeSeconds = 30;
    private static readonly byte[] Purpose = "CounselLink Director Session Exchange v1\0"u8.ToArray();

    internal static string Issue(DirectorBridgeIdentity identity, Guid challenge, ECDsa privateKey, DateTimeOffset now)
    {
        if (!ValidIdentity(identity, now) || privateKey.KeySize != 256 || challenge == Guid.Empty)
            throw new ArgumentException("Director session identity or signing key refused.");

        var issued = now.ToUnixTimeSeconds();
        var expires = Math.Min(issued + LifetimeSeconds, identity.SessionExpires.ToUnixTimeSeconds());
        if (expires <= issued)
            throw new ArgumentException("Director session is about to expire.");
        var claims = new DirectorBridgeClaims(Issuer, Audience, challenge, issued, expires, identity);
        var body = JsonSerializer.SerializeToUtf8Bytes(claims);
        var signature = privateKey.SignData(SignedBytes(body), HashAlgorithmName.SHA256);
        return Convert.ToBase64String(body) + "." + Convert.ToBase64String(signature);
    }

    internal static DirectorBridgeClaims? Verify(string? assertion, ECDsa publicKey, DateTimeOffset now)
    {
        if (assertion is null or { Length: < 1 or > 2048 } || publicKey.KeySize != 256 ||
            assertion.Any(char.IsWhiteSpace))
            return null;
        var separator = assertion.IndexOf('.');
        if (separator <= 0 || separator != assertion.LastIndexOf('.'))
            return null;

        try
        {
            var body = Convert.FromBase64String(assertion[..separator]);
            var signature = Convert.FromBase64String(assertion[(separator + 1)..]);
            if (signature.Length != 64 || !publicKey.VerifyData(SignedBytes(body), signature, HashAlgorithmName.SHA256))
                return null;

            var claims = JsonSerializer.Deserialize<DirectorBridgeClaims>(body);
            var current = now.ToUnixTimeSeconds();
            return claims is { Issuer: Issuer, Audience: Audience } && claims.Id != Guid.Empty &&
                claims.IssuedAt >= current - LifetimeSeconds && claims.IssuedAt <= current &&
                claims.Expires > current && claims.Expires <= claims.IssuedAt + LifetimeSeconds &&
                claims.Identity is { } identity && ValidIdentity(identity, now) &&
                claims.Expires <= identity.SessionExpires.ToUnixTimeSeconds() ? claims : null;
        }
        catch (Exception error) when (error is FormatException or JsonException or CryptographicException)
        {
            return null;
        }
    }

    private static bool ValidIdentity(DirectorBridgeIdentity identity, DateTimeOffset now) =>
        identity.Account != Guid.Empty && identity.LegacySession != Guid.Empty &&
        identity.Employee is { Length: 7 } && identity.Employee.All(character =>
            char.IsAsciiDigit(character) || char.IsAsciiLetterUpper(character)) &&
        identity.SessionExpires > now;

    private static byte[] SignedBytes(byte[] body) => [.. Purpose, .. body];
}

// The exchange receiver issues challenges. A restarted receiver has no pending
// challenges, so it also refuses assertions from before its restart.
internal sealed class DirectorBridgeReplayLedger
{
    private readonly ConcurrentDictionary<Guid, long> pending = new();
    private readonly object issuanceLock = new();

    internal Guid? Begin(DateTimeOffset now)
    {
        var current = now.ToUnixTimeSeconds();
        lock (issuanceLock)
        {
            foreach (var item in pending)
            {
                if (item.Value <= current)
                    pending.TryRemove(item);
            }
            if (pending.Count >= 256)
                return null;

            var challenge = Guid.NewGuid();
            return pending.TryAdd(challenge, current + DirectorBridgeAssertion.LifetimeSeconds) ? challenge : null;
        }
    }

    internal bool Consume(DirectorBridgeClaims claims, DateTimeOffset now)
    {
        var current = now.ToUnixTimeSeconds();
        if (claims.Expires <= current)
            return false;

        return pending.TryRemove(claims.Id, out var deadline) && deadline > current;
    }
}
