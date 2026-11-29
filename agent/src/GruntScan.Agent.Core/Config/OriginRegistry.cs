using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace GruntScan.Agent.Config;

/// <summary>Paired sites and their tokens. Thread-safe; every change is saved at once.</summary>
public sealed class OriginRegistry
{
    private readonly IConfigStore _store;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly AgentConfig _config;

    public OriginRegistry(IConfigStore store, TimeProvider time)
    {
        _store = store;
        _time = time;
        _config = store.Load();
    }

    /// <summary>Raised after a site is paired or forgotten (the tray list refreshes).</summary>
    public event Action? Changed;

    public int Port
    {
        get { lock (_gate) return _config.Port; }
    }

    public IReadOnlyList<PairedOrigin> List()
    {
        lock (_gate)
            return _config.Origins
                .Select(o => new PairedOrigin { Origin = o.Origin, TokenHash = o.TokenHash, PairedAt = o.PairedAt })
                .ToList();
    }

    public bool IsPaired(string origin)
    {
        lock (_gate)
            return _config.Origins.Any(o => o.Origin == origin);
    }

    /// <summary>Whether <paramref name="token"/> was issued to <paramref name="origin"/>.</summary>
    public bool IsValid(string origin, string? token)
    {
        if (string.IsNullOrEmpty(token))
            return false;
        var hash = Hash(token);
        lock (_gate)
        {
            var entry = _config.Origins.FirstOrDefault(o => o.Origin == origin);
            return entry is not null
                && CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(entry.TokenHash), Encoding.ASCII.GetBytes(hash));
        }
    }

    /// <summary>Pairs the site (again) and returns its new token; an older token stops working.</summary>
    public string Pair(string origin)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        lock (_gate)
        {
            _config.Origins.RemoveAll(o => o.Origin == origin);
            _config.Origins.Add(new PairedOrigin
            {
                Origin = origin,
                TokenHash = Hash(token),
                PairedAt = _time.GetUtcNow(),
            });
            _store.Save(_config);
        }
        Changed?.Invoke();
        return token;
    }

    public bool Forget(string origin)
    {
        bool removed;
        lock (_gate)
        {
            removed = _config.Origins.RemoveAll(o => o.Origin == origin) > 0;
            if (removed)
                _store.Save(_config);
        }
        if (removed)
            Changed?.Invoke();
        return removed;
    }

    internal static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
