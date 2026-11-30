using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAPS2.Images;
using NAPS2.Pdf;
using NAPS2.Scan;

namespace GruntScan.Agent.Scanning;

public sealed record DeviceInfo(string Driver, string Id, string Name);

/// <summary>What one driver found, or why it could not search (the tray's "Перевірити сканери…").</summary>
public sealed record DriverReport(string Driver, IReadOnlyList<DeviceInfo> Devices, string? Error);

public sealed record DeviceCaps(IReadOnlyList<string> Sources, IReadOnlyList<int> Dpi, IReadOnlyList<string> Colors);

/// <summary>What the site asks for. Values are the API's words, see <see cref="ScanWords"/>.</summary>
public sealed record ScanRequest
{
    public required string Driver { get; init; }
    public required string DeviceId { get; init; }
    public string Source { get; init; } = ScanWords.SourceAuto;
    public int Dpi { get; init; } = 200;
    public string Color { get; init; } = ScanWords.ColorColor;
    /// <summary>Show the driver's own window (WIA/TWAIN) instead of scanning with these settings.</summary>
    public bool NativeUi { get; init; }
}

public static class ScanWords
{
    public const string SourceAuto = "auto";
    public const string SourceFlatbed = "flatbed";
    public const string SourceFeeder = "feeder";
    public const string SourceDuplex = "duplex";
    public const string ColorColor = "color";
    public const string ColorGray = "gray";
    public const string ColorBw = "bw";

    public static readonly IReadOnlyList<string> Sources = [SourceAuto, SourceFlatbed, SourceFeeder, SourceDuplex];
    public static readonly IReadOnlyList<string> Colors = [ColorColor, ColorGray, ColorBw];

    public static string DriverName(Driver driver) => driver.ToString().ToLowerInvariant();

    public static Driver? ParseDriver(string? name) =>
        Enum.TryParse<Driver>(name, ignoreCase: true, out var d) && d != Driver.Default ? d : null;

    public static PaperSource ToPaperSource(string source) => source switch
    {
        SourceFlatbed => PaperSource.Flatbed,
        SourceFeeder => PaperSource.Feeder,
        SourceDuplex => PaperSource.Duplex,
        _ => PaperSource.Auto,
    };

    public static BitDepth ToBitDepth(string color) => color switch
    {
        ColorGray => BitDepth.Grayscale,
        ColorBw => BitDepth.BlackAndWhite,
        _ => BitDepth.Color,
    };
}

public sealed class ScannerOptions
{
    /// <summary>
    /// NAPS2 image backend, chosen by the shell: GDI+ on Windows (nothing to ship), Skia for
    /// development on Linux. The core stays free of either.
    /// </summary>
    public required ImageContext ImageContext { get; init; }

    /// <summary>Drivers to search; <c>null</c> → the platform's (WIA+TWAIN+ESCL, SANE+ESCL, Apple+ESCL).</summary>
    public IReadOnlyList<Driver>? Drivers { get; init; }

    /// <summary>Extra setup of the NAPS2 context (Windows: <c>SetUpWin32Worker()</c> for 32-bit TWAIN).</summary>
    public Action<ScanningContext>? ConfigureContext { get; init; }

    /// <summary>Owner window for the driver's own dialog (Windows shell).</summary>
    public Func<IntPtr>? DialogParent { get; init; }

    /// <summary>How long one driver may search for devices (network ESCL discovery never "ends").</summary>
    public TimeSpan DeviceSearchTimeout { get; init; } = TimeSpan.FromSeconds(6);

    public ILogger Logger { get; init; } = NullLogger.Instance;

    public static IReadOnlyList<Driver> PlatformDrivers()
    {
        if (Compat.IsWindows)
            return [Driver.Wia, Driver.Twain, Driver.Escl];
        if (Compat.IsMacOS)
            return [Driver.Apple, Driver.Escl];
        return [Driver.Sane, Driver.Escl];
    }
}

/// <summary>NAPS2.Sdk behind the few calls the HTTP API needs.</summary>
public sealed class Scanner : IDisposable
{
    public const int JpegQuality = 85;

    private readonly ScannerOptions _options;
    private readonly ScanningContext _context;
    private readonly ScanController _controller;
    // Found devices by (driver, id): ESCL devices need their ConnectionUri to scan.
    private readonly ConcurrentDictionary<(Driver, string), ScanDevice> _known = new();

    public Scanner(ScannerOptions options)
    {
        _options = options;
        _context = new ScanningContext(options.ImageContext);
        options.ConfigureContext?.Invoke(_context);
        _controller = new ScanController(_context);
        Drivers = options.Drivers ?? ScannerOptions.PlatformDrivers();
    }

    public IReadOnlyList<Driver> Drivers { get; }

    public bool Supports(Driver driver) => Drivers.Contains(driver);

    public const int MaxSearchSeconds = 30;

    /// <param name="timeout">How long each driver may search; <c>null</c> — <see cref="ScannerOptions.DeviceSearchTimeout"/>.
    /// Network (ESCL) devices may need longer than the default.</param>
    public async Task<IReadOnlyList<DeviceInfo>> GetDevices(CancellationToken cancel, TimeSpan? timeout = null) =>
        (await Diagnose(cancel, timeout).ConfigureAwait(false)).SelectMany(r => r.Devices).ToList();

    /// <summary>Every driver's result, errors included (one broken driver does not hide the others).</summary>
    public async Task<IReadOnlyList<DriverReport>> Diagnose(CancellationToken cancel, TimeSpan? timeout = null) =>
        await Task.WhenAll(Drivers.Select(d => Search(d, timeout ?? _options.DeviceSearchTimeout, cancel))).ConfigureAwait(false);

    private async Task<DriverReport> Search(Driver driver, TimeSpan searchTime, CancellationToken cancel)
    {
        var found = new List<DeviceInfo>();
        string? error = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(searchTime);
        try
        {
            await foreach (var device in _controller.GetDevices(driver, timeout.Token))
            {
                _known[(driver, device.ID)] = device;
                found.Add(new DeviceInfo(ScanWords.DriverName(driver), device.ID, device.Name));
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            // Search time is up — keep what was found.
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // One broken driver (no TWAIN DSM, no libsane) must not hide the others.
            _options.Logger.LogWarning(e, "Device search failed for {Driver}", driver);
            error = e.Message;
        }
        return new DriverReport(ScanWords.DriverName(driver), found, error);
    }

    public async Task<DeviceCaps> GetCaps(Driver driver, string deviceId, CancellationToken cancel)
    {
        var caps = await _controller.GetCaps(Device(driver, deviceId), cancel);
        var paper = caps.PaperSourceCaps;
        var sources = new List<string> { ScanWords.SourceAuto };
        if (paper is null || paper.SupportsFlatbed) sources.Add(ScanWords.SourceFlatbed);
        if (paper is null || paper.SupportsFeeder) sources.Add(ScanWords.SourceFeeder);
        if (paper is null || paper.SupportsDuplex) sources.Add(ScanWords.SourceDuplex);

        PerSourceCaps?[] perSource = [caps.FlatbedCaps, caps.FeederCaps, caps.DuplexCaps];
        var dpi = perSource
            .SelectMany(s => s?.DpiCaps?.CommonValues ?? s?.DpiCaps?.Values ?? [])
            .Distinct().OrderBy(d => d).ToList();
        var depths = perSource.Select(s => s?.BitDepthCaps).Where(b => b is not null).ToList();
        var colors = depths.Count == 0
            ? ScanWords.Colors.ToList()
            : ScanWords.Colors.Where(c => depths.Any(b => c switch
            {
                ScanWords.ColorGray => b!.SupportsGrayscale,
                ScanWords.ColorBw => b!.SupportsBlackAndWhite,
                _ => b!.SupportsColor,
            })).ToList();
        return new DeviceCaps(sources, dpi, colors);
    }

    public async IAsyncEnumerable<ProcessedImage> Scan(
        ScanRequest request, [EnumeratorCancellation] CancellationToken cancel)
    {
        var driver = ScanWords.ParseDriver(request.Driver)
            ?? throw new ArgumentException($"Unknown driver {request.Driver}");
        var options = new ScanOptions
        {
            Driver = driver,
            Device = Device(driver, request.DeviceId),
            PaperSource = ScanWords.ToPaperSource(request.Source),
            Dpi = request.Dpi,
            BitDepth = ScanWords.ToBitDepth(request.Color),
            PageSize = request.NativeUi ? null : PageSize.A4,
            UseNativeUI = request.NativeUi,
            DialogParent = _options.DialogParent?.Invoke() ?? IntPtr.Zero,
        };
        await foreach (var image in _controller.Scan(options, cancel))
            yield return image;
    }

    public async Task<byte[]> Thumbnail(ProcessedImage image, int size)
    {
        using var thumb = await new ThumbnailRenderer(_context.ImageContext).Render(image, size);
        return thumb.SaveToMemoryStream(ImageFileFormat.Jpeg, new ImageSaveOptions { Quality = 75 }).ToArray();
    }

    public byte[] Jpeg(ProcessedImage image)
    {
        using var rendered = image.Render();
        return rendered.SaveToMemoryStream(ImageFileFormat.Jpeg, new ImageSaveOptions { Quality = JpegQuality }).ToArray();
    }

    public async Task<byte[]> Pdf(IReadOnlyList<ProcessedImage> pages)
    {
        using var stream = new MemoryStream();
        await new PdfExporter(_context).Export(stream, pages.ToList());
        return stream.ToArray();
    }

    private ScanDevice Device(Driver driver, string id) =>
        _known.TryGetValue((driver, id), out var device) ? device : new ScanDevice(driver, id, id);

    public void Dispose() => _context.Dispose();
}
