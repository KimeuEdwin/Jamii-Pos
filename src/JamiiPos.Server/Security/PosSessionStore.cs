using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.Server.Security;

public sealed class PosSessionStore
{
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
    private readonly ConcurrentDictionary<string, PosSession> _sessions = new(StringComparer.Ordinal);

    public (string Token, PosUser User) Create(PosUser user)
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        _sessions[token] = new PosSession(user, DateTimeOffset.UtcNow.Add(SessionLifetime));
        return (token, user);
    }

    public bool TryGetUser(string token, out PosUser user)
    {
        if (_sessions.TryGetValue(token, out var session))
        {
            if (session.ExpiresUtc > DateTimeOffset.UtcNow)
            {
                user = session.User;
                return true;
            }

            _sessions.TryRemove(token, out _);
        }

        user = null!;
        return false;
    }

    public void Remove(string token) => _sessions.TryRemove(token, out _);

    private sealed record PosSession(PosUser User, DateTimeOffset ExpiresUtc);
}
