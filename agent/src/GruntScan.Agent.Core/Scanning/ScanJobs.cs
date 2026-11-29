using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAPS2.Images;

namespace GruntScan.Agent.Scanning;

public enum ScanState
{
    Scanning,
    Ready,
    Failed,
    Cancelled,
}

public sealed record ScanJobView(string Id, string State, int Pages, string? Error);

/// <summary>
/// One scanning session of a site: pages from one or more passes ("one more page"), kept in
/// memory until the site takes the result and deletes the job, or it idles out.
/// </summary>
public sealed class ScanJob
{
    private readonly Lock _gate = new();
    private readonly List<ProcessedImage> _pages = [];
    private CancellationTokenSource _cancel = new();

    internal ScanJob(string origin, ScanRequest request, DateTimeOffset now)
    {
        Origin = origin;
        Request = request;
        Touched = now;
    }

    public string Id { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
    public string Origin { get; }
    public ScanRequest Request { get; private set; }
    public ScanState State { get; private set; } = ScanState.Ready;
    public string? Error { get; private set; }
    internal DateTimeOffset Touched { get; set; }
    internal bool Removed { get; private set; }

    public int PageCount
    {
        get { lock (_gate) return _pages.Count; }
    }

    public ScanJobView View()
    {
        lock (_gate)
            return new ScanJobView(Id, State.ToString().ToLowerInvariant(), _pages.Count, Error);
    }

    /// <summary>A clone of page <paramref name="n"/> (1-based) — dispose it; <c>null</c> if no such page.</summary>
    public ProcessedImage? ClonePage(int n)
    {
        lock (_gate)
            return n >= 1 && n <= _pages.Count ? _pages[n - 1].Clone() : null;
    }

    /// <summary>Clones of all pages — dispose them.</summary>
    public List<ProcessedImage> ClonePages()
    {
        lock (_gate)
            return _pages.Select(p => p.Clone()).ToList();
    }

    public bool RemovePage(int n)
    {
        ProcessedImage page;
        lock (_gate)
        {
            if (n < 1 || n > _pages.Count)
                return false;
            page = _pages[n - 1];
            _pages.RemoveAt(n - 1);
        }
        page.Dispose();
        return true;
    }

    internal CancellationToken BeginPass(ScanRequest request)
    {
        lock (_gate)
        {
            Request = request;
            State = ScanState.Scanning;
            Error = null;
            _cancel = new CancellationTokenSource();
            return _cancel.Token;
        }
    }

    internal void AddPage(ProcessedImage page)
    {
        lock (_gate)
        {
            if (!Removed)
            {
                _pages.Add(page);
                return;
            }
        }
        page.Dispose();
    }

    internal void EndPass(ScanState state, string? error)
    {
        lock (_gate)
        {
            State = state;
            Error = error;
        }
    }

    internal void Remove()
    {
        List<ProcessedImage> pages;
        lock (_gate)
        {
            Removed = true;
            _cancel.Cancel();
            pages = [.. _pages];
            _pages.Clear();
        }
        foreach (var p in pages)
            p.Dispose();
    }
}

public enum StartResult
{
    Started,
    /// <summary>Another scan is running (one scanner, one pass at a time).</summary>
    Busy,
    TooManyJobs,
    NotFound,
}

/// <summary>Scan jobs of all sites; a site sees only its own. One scan pass runs at a time.</summary>
public sealed class ScanJobManager : IDisposable
{
    public const int MaxJobsPerOrigin = 5;
    public static readonly TimeSpan IdleLifetime = TimeSpan.FromMinutes(30);

    private readonly Scanner _scanner;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, ScanJob> _jobs = new();
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly ITimer _sweeper;

    public ScanJobManager(Scanner scanner, TimeProvider time, ILogger? logger = null)
    {
        _scanner = scanner;
        _time = time;
        _logger = logger ?? NullLogger.Instance;
        _sweeper = time.CreateTimer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public ScanJob? Get(string origin, string id)
    {
        if (!_jobs.TryGetValue(id, out var job) || job.Origin != origin)
            return null;
        job.Touched = _time.GetUtcNow();
        return job;
    }

    public (StartResult Result, ScanJob? Job) Start(string origin, ScanRequest request)
    {
        if (_jobs.Values.Count(j => j.Origin == origin) >= MaxJobsPerOrigin)
            return (StartResult.TooManyJobs, null);
        if (!_busy.Wait(0))
            return (StartResult.Busy, null);
        var job = new ScanJob(origin, request, _time.GetUtcNow());
        _jobs[job.Id] = job;
        Run(job, request);
        return (StartResult.Started, job);
    }

    /// <summary>One more pass into the same job (next page on the glass); <paramref name="request"/> overrides settings.</summary>
    public StartResult Continue(string origin, string id, ScanRequest? request = null)
    {
        var job = Get(origin, id);
        if (job is null)
            return StartResult.NotFound;
        if (!_busy.Wait(0))
            return StartResult.Busy;
        if (job.State == ScanState.Scanning)
        {
            _busy.Release();
            return StartResult.Busy;
        }
        Run(job, request ?? job.Request);
        return StartResult.Started;
    }

    public bool Delete(string origin, string id)
    {
        var job = Get(origin, id);
        if (job is null || !_jobs.TryRemove(id, out _))
            return false;
        job.Remove();
        return true;
    }

    /// <summary>Drops every job of a site (it was unpaired).</summary>
    public void DeleteAll(string origin)
    {
        foreach (var job in _jobs.Values.Where(j => j.Origin == origin).ToList())
            Delete(origin, job.Id);
    }

    private void Run(ScanJob job, ScanRequest request)
    {
        var cancel = job.BeginPass(request);
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var page in _scanner.Scan(request, cancel))
                    job.AddPage(page);
                job.EndPass(ScanState.Ready, null);
            }
            catch (OperationCanceledException)
            {
                job.EndPass(ScanState.Cancelled, null);
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Scan failed on {Driver} {Device}", request.Driver, request.DeviceId);
                job.EndPass(ScanState.Failed, e.Message);
            }
            finally
            {
                _busy.Release();
            }
        }, CancellationToken.None);
    }

    private void Sweep()
    {
        var cutoff = _time.GetUtcNow() - IdleLifetime;
        foreach (var job in _jobs.Values.Where(j => j.Touched < cutoff && j.State != ScanState.Scanning).ToList())
        {
            if (_jobs.TryRemove(job.Id, out _))
                job.Remove();
        }
    }

    public void Dispose()
    {
        _sweeper.Dispose();
        foreach (var job in _jobs.Values)
            job.Remove();
        _jobs.Clear();
    }
}
