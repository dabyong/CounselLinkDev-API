using System.Security.Cryptography;

namespace CounselLink.DirectorIntegration;

internal sealed class DirectorBridgeExchange(TimeProvider clock, DirectorBridgeReplayLedger challenges)
{
    internal Guid? Begin() => challenges.Begin(clock.GetUtcNow());

    internal async Task<string?> Issue(Guid challenge, ECDsa signingKey,
        Func<CancellationToken, Task<DirectorBridgeIdentity?>> validateLegacySession,
        Func<DirectorBridgeIdentity, CancellationToken, Task<bool>> isDirector,
        CancellationToken cancellationToken)
    {
        var identity = await validateLegacySession(cancellationToken);
        if (identity is null || !await isDirector(identity, cancellationToken) ||
            identity.SessionExpires.ToUnixTimeSeconds() <= clock.GetUtcNow().ToUnixTimeSeconds())
            return null;

        return DirectorBridgeAssertion.Issue(identity, challenge, signingKey, clock.GetUtcNow());
    }

    internal async Task<DirectorBridgeIdentity?> Redeem(string? assertion, ECDsa verificationKey,
        Func<DirectorBridgeIdentity, CancellationToken, Task<bool>> validateDirectorAndLegacySession,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var claims = DirectorBridgeAssertion.Verify(assertion, verificationKey, now);
        if (claims is null || !challenges.Consume(claims, now))
            return null;

        if (!await validateDirectorAndLegacySession(claims.Identity, cancellationToken) ||
            claims.Expires <= clock.GetUtcNow().ToUnixTimeSeconds())
            return null;
        return claims.Identity;
    }
}
