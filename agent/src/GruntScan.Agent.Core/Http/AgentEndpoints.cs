using System.Text.Json.Serialization;
using GruntScan.Agent.Config;
using GruntScan.Agent.Pairing;
using GruntScan.Agent.Scanning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace GruntScan.Agent.Http;

public sealed record AgentEndpointsOptions(int Port);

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
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed partial class AgentJson : JsonSerializerContext;

/// <summary>The HTTP API (see apps/scan/PLAN.md, «Агент» and «Контракт з агентом»).</summary>
public static class AgentEndpoints
{
    public const int MinDpi = 50;
    public const int MaxDpi = 1200;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/status", (HttpContext ctx, OriginRegistry registry) =>
        {
            var origin = Origin(ctx);
            var paired = origin is not null && registry.IsValid(origin, LoopbackGuard.BearerToken(ctx.Request));
            return Results.Ok(new StatusResponse(AgentInfo.Version, paired));
        });

        app.MapPost("/pair", (HttpContext ctx, PairingService pairing) =>
        {
            var origin = Origin(ctx);
            if (origin is null)
                return Text(StatusCodes.Status400BadRequest, "Спарювання — лише зі сторінки сайту (потрібен Origin)");
            var request = pairing.Start(origin);
            return request is null
                ? Text(StatusCodes.Status429TooManyRequests, "Забагато спарювань одночасно — спробуйте за хвилину")
                : Results.Ok(new PairStartResponse(request.Id));
        });

        app.MapPost("/pair/confirm", (HttpContext ctx, PairConfirmRequest body, PairingService pairing) =>
        {
            var origin = Origin(ctx);
            if (origin is null || string.IsNullOrEmpty(body.PairingId) || string.IsNullOrEmpty(body.Code))
                return Text(StatusCodes.Status400BadRequest, "Потрібні pairing_id і code");
            var (result, token) = pairing.Confirm(origin, body.PairingId, body.Code);
            return result switch
            {
                ConfirmResult.Ok => Results.Ok(new PairConfirmResponse(token!)),
                ConfirmResult.WrongCode => Text(StatusCodes.Status400BadRequest, "Невірний код"),
                _ => Text(StatusCodes.Status410Gone, "Спарювання не знайдено або час минув — почніть знову"),
            };
        });

        app.MapDelete("/pair", (HttpContext ctx, OriginRegistry registry, ScanJobManager jobs) =>
        {
            var origin = Origin(ctx)!;
            jobs.DeleteAll(origin);
            registry.Forget(origin);
            return Results.NoContent();
        });

        app.MapGet("/devices", async (Scanner scanner, CancellationToken cancel) =>
            Results.Ok(await scanner.GetDevices(cancel)));

        app.MapGet("/devices/caps", async (string? driver, string? id, Scanner scanner, CancellationToken cancel) =>
        {
            var d = ScanWords.ParseDriver(driver);
            if (d is null || !scanner.Supports(d.Value) || string.IsNullOrEmpty(id))
                return Text(StatusCodes.Status400BadRequest, "Потрібні driver і id");
            try
            {
                return Results.Ok(await scanner.GetCaps(d.Value, id, cancel));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Text(StatusCodes.Status502BadGateway, e.Message);
            }
        });

        app.MapPost("/scans", (HttpContext ctx, ScanRequestBody body, Scanner scanner, ScanJobManager jobs) =>
        {
            var (request, error) = Validate(body, null, scanner);
            if (request is null)
                return Text(StatusCodes.Status400BadRequest, error!);
            var (result, job) = jobs.Start(Origin(ctx)!, request);
            return result switch
            {
                StartResult.Started => Results.Accepted($"/scans/{job!.Id}", new ScanStartResponse(job.Id)),
                StartResult.TooManyJobs => Text(StatusCodes.Status429TooManyRequests, "Забагато незавершених сканувань"),
                _ => Busy(),
            };
        });

        app.MapGet("/scans/{id}", (HttpContext ctx, string id, ScanJobManager jobs) =>
            jobs.Get(Origin(ctx)!, id) is { } job ? Results.Ok(job.View()) : NotFound());

        // One more pass into the same job; the body (optional) overrides the job's settings.
        app.MapPost("/scans/{id}/pages", async (HttpContext ctx, string id, Scanner scanner, ScanJobManager jobs) =>
        {
            var origin = Origin(ctx)!;
            var job = jobs.Get(origin, id);
            if (job is null)
                return NotFound();
            ScanRequest? request = null;
            if (ctx.Request.ContentLength > 0)
            {
                var body = await ctx.Request.ReadFromJsonAsync(AgentJson.Default.ScanRequestBody);
                (request, var error) = Validate(body ?? new ScanRequestBody(), job.Request, scanner);
                if (request is null)
                    return Text(StatusCodes.Status400BadRequest, error!);
            }
            return jobs.Continue(origin, id, request) switch
            {
                StartResult.Started => Results.Accepted($"/scans/{id}", new ScanStartResponse(id)),
                StartResult.NotFound => NotFound(),
                _ => Busy(),
            };
        });

        app.MapGet("/scans/{id}/pages/{n:int}/thumb", async (
            HttpContext ctx, string id, int n, int? size, Scanner scanner, ScanJobManager jobs) =>
        {
            using var page = jobs.Get(Origin(ctx)!, id)?.ClonePage(n);
            if (page is null)
                return NotFound();
            return Results.Bytes(await scanner.Thumbnail(page, Math.Clamp(size ?? 256, 64, 1024)), "image/jpeg");
        });

        app.MapDelete("/scans/{id}/pages/{n:int}", (HttpContext ctx, string id, int n, ScanJobManager jobs) =>
            jobs.Get(Origin(ctx)!, id)?.RemovePage(n) == true ? Results.NoContent() : NotFound());

        app.MapGet("/scans/{id}/result", async (
            HttpContext ctx, string id, string? format, int? page, Scanner scanner, ScanJobManager jobs) =>
        {
            var job = jobs.Get(Origin(ctx)!, id);
            if (job is null)
                return NotFound();
            if (job.State == ScanState.Scanning)
                return Text(StatusCodes.Status409Conflict, "Сканування ще триває");
            switch (format ?? "pdf")
            {
                case "pdf":
                {
                    var pages = job.ClonePages();
                    try
                    {
                        if (pages.Count == 0)
                            return Text(StatusCodes.Status409Conflict, "Немає жодної сторінки");
                        return Results.File(await scanner.Pdf(pages), "application/pdf", "scan.pdf");
                    }
                    finally
                    {
                        pages.ForEach(p => p.Dispose());
                    }
                }
                case "jpeg":
                {
                    var n = page ?? (job.PageCount == 1 ? 1 : 0);
                    if (n == 0)
                        return Text(StatusCodes.Status400BadRequest, "Сторінок кілька — вкажіть page");
                    using var image = job.ClonePage(n);
                    return image is null ? NotFound() : Results.File(scanner.Jpeg(image), "image/jpeg", $"scan-{n}.jpg");
                }
                default:
                    return Text(StatusCodes.Status400BadRequest, "format — pdf або jpeg");
            }
        });

        app.MapDelete("/scans/{id}", (HttpContext ctx, string id, ScanJobManager jobs) =>
            jobs.Delete(Origin(ctx)!, id) ? Results.NoContent() : NotFound());
    }

    internal static (ScanRequest? Request, string? Error) Validate(ScanRequestBody body, ScanRequest? basis, Scanner scanner)
    {
        var driverName = body.Driver ?? basis?.Driver;
        var driver = ScanWords.ParseDriver(driverName);
        if (driver is null || !scanner.Supports(driver.Value))
            return (null, $"Драйвер не підтримується: {driverName}");
        var deviceId = body.DeviceId ?? basis?.DeviceId;
        if (string.IsNullOrEmpty(deviceId))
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

    private static string? Origin(HttpContext ctx) => ctx.Items[LoopbackGuard.OriginItem] as string;

    private static IResult Text(int status, string message) =>
        Results.Text(message, "text/plain; charset=utf-8", statusCode: status);

    private static IResult NotFound() => Text(StatusCodes.Status404NotFound, "Сканування не знайдено");

    private static IResult Busy() => Text(StatusCodes.Status409Conflict, "Сканер зайнятий — дочекайтеся кінця сканування");
}
