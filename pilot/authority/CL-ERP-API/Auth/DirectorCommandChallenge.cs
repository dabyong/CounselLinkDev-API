using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace CounselLink.DirectorIntegration;

internal sealed record DirectorCommandSelection(Guid LegacySession, Guid ProtectedSession,
    Guid Account, Guid Preview, string Operation, Guid Target, string Digest);

internal sealed class DirectorCommandChallenges(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, Pending> pending = new(StringComparer.Ordinal);
    private readonly object issuanceLock = new();

    // Only the authenticated server initiates a handoff, using the approved
    // protected preview's operation, target and full command digest.
    internal string? Open(DirectorCommandSelection selection)
    {
        if (selection.LegacySession == Guid.Empty || selection.ProtectedSession == Guid.Empty ||
            selection.Account == Guid.Empty || selection.Preview == Guid.Empty ||
            string.IsNullOrWhiteSpace(selection.Operation) || selection.Target == Guid.Empty ||
            selection.Digest is not { Length: 64 } || !selection.Digest.All(char.IsAsciiHexDigit))
            return null;

        lock (issuanceLock)
        {
            var now = clock.GetUtcNow();
            foreach (var item in pending)
            {
                if (item.Value.Deadline <= now)
                    pending.TryRemove(item);
            }
            if (pending.Count >= 256)
                return null;

            var challenge = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return pending.TryAdd(challenge, new(selection, now.AddMinutes(1))) ? challenge : null;
        }
    }

    // Claiming a selection opens a ceremony. It is not a command confirmation.
    internal DirectorCommandSelection? Claim(string? challenge, Guid account, Guid legacySession, Guid protectedSession)
    {
        if (challenge is not { Length: 43 } || !pending.TryGetValue(challenge, out var expected) ||
            expected.Deadline <= clock.GetUtcNow() || expected.Selection.Account != account ||
            expected.Selection.LegacySession != legacySession || expected.Selection.ProtectedSession != protectedSession ||
            !pending.TryRemove(new(challenge, expected)))
            return null;

        return expected.Selection;
    }

    private sealed record Pending(DirectorCommandSelection Selection, DateTimeOffset Deadline);
}
