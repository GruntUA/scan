using System.Security.Cryptography;
using System.Text;
using GruntScan.Agent.Config;

namespace GruntScan.Agent.Pairing;

/// <summary>A pairing in progress: the agent shows <see cref="Code"/> next to <see cref="Origin"/>.</summary>
public sealed record PairingRequest(string Id, string Origin, string Code, DateTimeOffset ExpiresAt);

public enum PairingEnd
{
    Confirmed,
    Expired,
    Cancelled,
    TooManyAttempts,
    /// <summary>The same site started a new pairing; the old code is void.</summary>
    Replaced,
}

public enum ConfirmResult
{
    Ok,
    WrongCode,
    /// <summary>Unknown id, another site's id, expired, or burnt by wrong codes.</summary>
    NotFound,
}

/// <summary>
/// Pairing by a code shown in the agent's own window: a site gets a token only if the person at
/// this computer reads the code from the agent and types it into that site.
/// </summary>
/// <remarks>
/// <c>POST /pair</c> is open to any site, so it is bounded: one pending pairing per site (a new
/// one replaces it), at most <see cref="MaxPending"/> at once, codes live <see cref="Lifetime"/>
/// and die after <see cref="MaxAttempts"/> wrong guesses (10⁶ codes → guessing is hopeless).
/// </remarks>
public sealed class PairingService(OriginRegistry registry, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    public const int MaxAttempts = 5;
    public const int MaxPending = 3;

    private sealed class Pending(PairingRequest request)
    {
        public PairingRequest Request { get; } = request;
        public int Attempts { get; set; }
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Pending> _pending = [];

    /// <summary>Show the code (raised on a pool thread — marshal to the UI thread).</summary>
    public event Action<PairingRequest>? Started;

    /// <summary>Hide the code. Raised once per started pairing.</summary>
    public event Action<PairingRequest, PairingEnd>? Ended;

    public IReadOnlyList<PairingRequest> PendingRequests
    {
        get
        {
            var ended = new List<(PairingRequest, PairingEnd)>();
            List<PairingRequest> result;
            lock (_gate)
            {
                Prune(ended);
                result = _pending.Values.Select(p => p.Request).ToList();
            }
            Raise(ended);
            return result;
        }
    }

    /// <summary>Starts a pairing for <paramref name="origin"/>, or <c>null</c> when too many are pending.</summary>
    public PairingRequest? Start(string origin)
    {
        var ended = new List<(PairingRequest, PairingEnd)>();
        PairingRequest? request = null;
        lock (_gate)
        {
            Prune(ended);
            foreach (var old in _pending.Values.Where(p => p.Request.Origin == origin).ToList())
            {
                _pending.Remove(old.Request.Id);
                ended.Add((old.Request, PairingEnd.Replaced));
            }
            if (_pending.Count < MaxPending)
            {
                request = new PairingRequest(
                    Id: Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
                    Origin: origin,
                    Code: RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6"),
                    ExpiresAt: time.GetUtcNow() + Lifetime);
                _pending[request.Id] = new Pending(request);
            }
        }
        Raise(ended);
        if (request is not null)
            Started?.Invoke(request);
        return request;
    }

    /// <summary>Checks the code typed on the site; on success the site is paired and gets its token.</summary>
    public (ConfirmResult Result, string? Token) Confirm(string origin, string pairingId, string code)
    {
        var ended = new List<(PairingRequest, PairingEnd)>();
        var result = ConfirmResult.NotFound;
        lock (_gate)
        {
            Prune(ended);
            if (_pending.TryGetValue(pairingId, out var pending) && pending.Request.Origin == origin)
            {
                if (CodesEqual(pending.Request.Code, code))
                {
                    _pending.Remove(pairingId);
                    ended.Add((pending.Request, PairingEnd.Confirmed));
                    result = ConfirmResult.Ok;
                }
                else
                {
                    result = ConfirmResult.WrongCode;
                    if (++pending.Attempts >= MaxAttempts)
                    {
                        _pending.Remove(pairingId);
                        ended.Add((pending.Request, PairingEnd.TooManyAttempts));
                    }
                }
            }
        }
        var token = result == ConfirmResult.Ok ? registry.Pair(origin) : null;
        Raise(ended);
        return (result, token);
    }

    /// <summary>The person closed the code window.</summary>
    public void Cancel(string pairingId)
    {
        PairingRequest? cancelled = null;
        lock (_gate)
        {
            if (_pending.Remove(pairingId, out var pending))
                cancelled = pending.Request;
        }
        if (cancelled is not null)
            Ended?.Invoke(cancelled, PairingEnd.Cancelled);
    }

    private void Prune(List<(PairingRequest, PairingEnd)> ended)
    {
        var now = time.GetUtcNow();
        foreach (var p in _pending.Values.Where(p => p.Request.ExpiresAt <= now).ToList())
        {
            _pending.Remove(p.Request.Id);
            ended.Add((p.Request, PairingEnd.Expired));
        }
    }

    private void Raise(List<(PairingRequest, PairingEnd)> ended)
    {
        foreach (var (request, end) in ended)
            Ended?.Invoke(request, end);
    }

    private static bool CodesEqual(string expected, string? actual) =>
        actual is not null
        && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual.Trim()));
}
