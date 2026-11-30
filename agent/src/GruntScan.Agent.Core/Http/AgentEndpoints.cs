using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GruntScan.Agent.Config;
using GruntScan.Agent.Pairing;
using GruntScan.Agent.Scanning;

namespace GruntScan.Agent.Http;

public sealed record StatusResponse(string Version, bool Paired);
public sealed record PairStartResponse(string PairingId);
public sealed record PairConfirmRequest(string? PairingId, string? Code);
public sealed record PairConfirmResponse(string Token);
public sealed record ScanStartResponse(string Id);

public sealed record ScanRequestBody
{
    public string? Driver { get; init; }
    public string? DeviceId { get; init; }
    public string? Source { get; init; }
    public int? Dpi { get; init; }
    public string? Color { get; init; }
    public bool? NativeUi { get; init; }
}

[JsonSerializable(typeof(StatusResponse))]
[JsonSerializable(typeof(PairStartResponse))]
[JsonSerializable(typeof(PairConfirmRequest))]
[JsonSerializable(typeof(PairConfirmResponse))]
[JsonSerializable(typeof(ScanStartResponse))]
[JsonSerializable(typeof(ScanRequestBody))]
[JsonSerializable(typeof(ScanJobView))]
[JsonSerializable(typeof(DeviceCaps))]
[JsonSerializable(typeof(IReadOnlyList<DeviceInfo>))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true)]
internal sealed partial class AgentJson : JsonSerializerContext;

/// <summary>The HTTP API (see apps/scan/PLAN.md, «Агент» and «Контракт з агентом»).</summary>
public static class AgentEndpoints
{
    public const int MinDpi = 50;
    public const int MaxDpi = 1200;

    public static void Map(Router app, OriginRegistry registry, PairingService pairing, Scanner scanner, ScanJobManager jobs)
    {
        app.Map("GET", "/status", (req, _) =>
        {
            var paired = req.Origin is { } origin && registry.IsValid(origin, LoopbackGuard.BearerToken(req));
            return Json(new StatusResponse(AgentInfo.Version, paired), AgentJson.Default.StatusResponse);
        });

        app.Map("POST", "/pair", (req, _) =>
        {
            if (req.Origin is not { } origin)
                return Text(StatusCodes.Status400BadRequest, "Спарювання — лише зі сторінки сайту (потрібен Origin)");
            var request = pairing.Start(origin);
            return request is null
                ? Text(StatusCodes.Status429TooManyRequests, "Забагато спарювань одночасно — спробуйте за хвилину")
                : Json(new PairStartResponse(request.Id), AgentJson.Default.PairStartResponse);
        });

        app.Map("POST", "/pair/confirm", (req, _) =>
        {
            var body = Body(req, AgentJson.Default.PairConfirmRequest);
            if (req.Origin is not { } origin || body is not { PairingId: { Length: > 0 } pairingId, Code: { Length: > 0 } code })
                return Text(StatusCodes.Status400BadRequest, "Потрібні pairing_id і code");
            var (result, token) = pairing.Confirm(origin, pairingId, code);
            return result switch
            {
                ConfirmResult.Ok => Json(new PairConfirmResponse(token!), AgentJson.Default.PairConfirmResponse),
                ConfirmResult.WrongCode => Text(StatusCodes.Status400BadRequest, "Невірний код"),
                _ => Text(StatusCodes.Status410Gone, "Спарювання не знайдено або час минув — почніть знову"),
            };
        });

        app.Map("DELETE", "/pair", (req, _) =>
        {
            var origin = req.Origin!;
            jobs.DeleteAll(origin);
            registry.Forget(origin);
            return AgentResponse.Empty(StatusCodes.Status204NoContent);
        });

        // ?timeout=N (seconds, 1–30): a longer search for network scanners ("Шукати ще раз").
        app.Map("GET", "/devices", async (req, _, cancel) =>
        {
            if (!TryInt(req, "timeout", out var seconds))
                return Text(StatusCodes.Status400BadRequest, "timeout — ціле число секунд");
            var timeout = seconds is { } t ? TimeSpan.FromSeconds(Math.Max(1, Math.Min(Scanner.MaxSearchSeconds, t))) : (TimeSpan?)null;
            return Json(await scanner.GetDevices(cancel, timeout), AgentJson.Default.IReadOnlyListDeviceInfo);
        });

        app.Map("GET", "/devices/caps", async (req, _, cancel) =>
        {
            var d = ScanWords.ParseDriver(req.QueryValue("driver"));
            if (d is null || !scanner.Supports(d.Value) || req.QueryValue("id") is not { Length: > 0 } id)
                return Text(StatusCodes.Status400BadRequest, "Потрібні driver і id");
            try
            {
                return Json(await scanner.GetCaps(d.Value, id, cancel), AgentJson.Default.DeviceCaps);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Text(StatusCodes.Status502BadGateway, e.Message);
            }
        });

        app.Map("POST", "/scans", (req, _) =>
        {
            var body = Body(req, AgentJson.Default.ScanRequestBody);
            if (body is null)
                return Text(StatusCodes.Status400BadRequest, "Потрібне тіло запиту (JSON)");
            var (request, error) = Validate(body, null, scanner);
            if (request is null)
                return Text(StatusCodes.Status400BadRequest, error!);
            var (result, job) = jobs.Start(req.Origin!, request);
            return result switch
            {
                StartResult.Started => Accepted(job!.Id),
                StartResult.TooManyJobs => Text(StatusCodes.Status429TooManyRequests, "Забагато незавершених сканувань"),
                _ => Busy(),
            };
        });

        app.Map("GET", "/scans/{id}", (req, v) =>
            jobs.Get(req.Origin!, v["id"]) is { } job ? Json(job.View(), AgentJson.Default.ScanJobView) : NotFound());

        // One more pass into the same job; the body (optional) overrides the job's settings.
        app.Map("POST", "/scans/{id}/pages", (req, v) =>
        {
            var origin = req.Origin!;
            var id = v["id"];
            var job = jobs.Get(origin, id);
            if (job is null)
                return NotFound();
            ScanRequest? request = null;
            if (req.Body.Length > 0)
            {
                var body = Body(req, AgentJson.Default.ScanRequestBody);
                if (body is null)
                    return Text(StatusCodes.Status400BadRequest, "Неправильне тіло запиту (JSON)");
                (request, var error) = Validate(body, job.Request, scanner);
                if (request is null)
                    return Text(StatusCodes.Status400BadRequest, error!);
            }
            return jobs.Continue(origin, id, request) switch
            {
                StartResult.Started => Accepted(id),
                StartResult.NotFound => NotFound(),
                _ => Busy(),
            };
        });

        app.Map("GET", "/scans/{id}/pages/{n:int}/thumb", async (req, v, _) =>
        {
            if (!TryInt(req, "size", out var size))
                return Text(StatusCodes.Status400BadRequest, "size — ціле число");
            using var page = jobs.Get(req.Origin!, v["id"])?.ClonePage(v.Int("n"));
            if (page is null)
                return NotFound();
            var side = Math.Max(64, Math.Min(1024, size ?? 256));
            return AgentResponse.Bytes(await scanner.Thumbnail(page, side), "image/jpeg");
        });

        app.Map("DELETE", "/scans/{id}/pages/{n:int}", (req, v) =>
            jobs.Get(req.Origin!, v["id"])?.RemovePage(v.Int("n")) == true
                ? AgentResponse.Empty(StatusCodes.Status204NoContent)
                : NotFound());

        app.Map("GET", "/scans/{id}/result", async (req, v, _) =>
        {
            var job = jobs.Get(req.Origin!, v["id"]);
            if (job is null)
                return NotFound();
            if (job.State == ScanState.Scanning)
                return Text(StatusCodes.Status409Conflict, "Сканування ще триває");
            switch (req.QueryValue("format") ?? "pdf")
            {
                case "pdf":
                {
                    var pages = job.ClonePages();
                    try
                    {
                        if (pages.Count == 0)
                            return Text(StatusCodes.Status409Conflict, "Немає жодної сторінки");
                        return AgentResponse.Bytes(await scanner.Pdf(pages), "application/pdf", "scan.pdf");
                    }
                    finally
                    {
                        pages.ForEach(p => p.Dispose());
                    }
                }
                case "jpeg":
                {
                    if (!TryInt(req, "page", out var page))
                        return Text(StatusCodes.Status400BadRequest, "page — ціле число");
                    var n = page ?? (job.PageCount == 1 ? 1 : 0);
                    if (n == 0)
                        return Text(StatusCodes.Status400BadRequest, "Сторінок кілька — вкажіть page");
                    using var image = job.ClonePage(n);
                    return image is null ? NotFound() : AgentResponse.Bytes(scanner.Jpeg(image), "image/jpeg", $"scan-{n}.jpg");
                }
                default:
                    return Text(StatusCodes.Status400BadRequest, "format — pdf або jpeg");
            }
        });

        app.Map("DELETE", "/scans/{id}", (req, v) =>
            jobs.Delete(req.Origin!, v["id"]) ? AgentResponse.Empty(StatusCodes.Status204NoContent) : NotFound());
    }

    internal static (ScanRequest? Request, string? Error) Validate(ScanRequestBody body, ScanRequest? basis, Scanner scanner)
    {
        var driverName = body.Driver ?? basis?.Driver;
        var driver = ScanWords.ParseDriver(driverName);
        if (driver is null || !scanner.Supports(driver.Value))
            return (null, $"Драйвер не підтримується: {driverName}");
        var deviceId = body.DeviceId ?? basis?.DeviceId;
        if (deviceId is null or "")
            return (null, "Потрібен device_id");
        var source = body.Source ?? basis?.Source ?? ScanWords.SourceAuto;
        if (!ScanWords.Sources.Contains(source))
            return (null, $"source — одне з: {string.Join(", ", ScanWords.Sources)}");
        var color = body.Color ?? basis?.Color ?? ScanWords.ColorColor;
        if (!ScanWords.Colors.Contains(color))
            return (null, $"color — одне з: {string.Join(", ", ScanWords.Colors)}");
        var dpi = body.Dpi ?? basis?.Dpi ?? 200;
        if (dpi is < MinDpi or > MaxDpi)
            return (null, $"dpi — від {MinDpi} до {MaxDpi}");
        return (new ScanRequest
        {
            Driver = ScanWords.DriverName(driver.Value),
            DeviceId = deviceId,
            Source = source,
            Dpi = dpi,
            Color = color,
            NativeUi = body.NativeUi ?? basis?.NativeUi ?? false,
        }, null);
    }

    /// <summary>The JSON body, or <c>null</c> when there is none or it does not parse.</summary>
    private static T? Body<T>(AgentRequest req, JsonTypeInfo<T> type) where T : class
    {
        if (req.Body.Length == 0)
            return null;
        try
        {
            return JsonSerializer.Deserialize(req.Body, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>An optional integer query parameter; <c>false</c> when it is there but not a number.</summary>
    private static bool TryInt(AgentRequest req, string name, out int? value)
    {
        value = null;
        if (req.QueryValue(name) is not { } raw)
            return true;
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
            return false;
        value = n;
        return true;
    }

    private static AgentResponse Json<T>(T value, JsonTypeInfo<T> type) => AgentResponse.Json(value, type);

    private static AgentResponse Accepted(string id)
    {
        var response = AgentResponse.Json(StatusCodes.Status202Accepted, new ScanStartResponse(id), AgentJson.Default.ScanStartResponse);
        response.Headers["Location"] = $"/scans/{id}";
        return response;
    }

    private static AgentResponse Text(int status, string message) => AgentResponse.Text(status, message);

    private static AgentResponse NotFound() => Text(StatusCodes.Status404NotFound, "Сканування не знайдено");

    private static AgentResponse Busy() => Text(StatusCodes.Status409Conflict, "Сканер зайнятий — дочекайтеся кінця сканування");
}
