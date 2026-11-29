using GruntScan.Agent.Config;
using Microsoft.AspNetCore.Http;

namespace GruntScan.Agent.Http;

/// <summary>
/// The agent's gate, before any endpoint:
/// <list type="number">
/// <item><c>Host</c> must be the loopback address with our port — a DNS-rebinding page has its own host name.</item>
/// <item><c>Origin</c>, when sent, must be an http(s) origin.</item>
/// <item>Open routes (<c>/status</c>, <c>POST /pair</c>, <c>/pair/confirm</c>) answer any site.</item>
/// <item>The rest — only a paired site with its own token. Others are cut off already at the
///   preflight (a <c>Bearer</c> request is never "simple"), so their scripts read nothing.</item>
/// </list>
/// </summary>
public sealed class LoopbackGuard(RequestDelegate next, OriginRegistry registry, AgentEndpointsOptions options)
{
    public const string OriginItem = "grunt.origin";

    private static readonly string[] OpenRoutes = ["GET /status", "POST /pair", "POST /pair/confirm"];

    public async Task InvokeAsync(HttpContext ctx)
    {
        var request = ctx.Request;
        var response = ctx.Response;
        response.Headers.CacheControl = "no-store";

        if (!HostAllowed(request.Host))
        {
            await Deny(ctx, StatusCodes.Status403Forbidden, "Недозволений Host");
            return;
        }

        string? origin = null;
        var rawOrigin = request.Headers.Origin.ToString();
        if (rawOrigin.Length > 0)
        {
            origin = Origins.Normalize(rawOrigin);
            if (origin is null)
            {
                await Deny(ctx, StatusCodes.Status403Forbidden, "Недозволений Origin");
                return;
            }
        }
        ctx.Items[OriginItem] = origin;

        var requestedMethod = request.Headers.AccessControlRequestMethod.ToString();
        var preflight = HttpMethods.IsOptions(request.Method) && requestedMethod.Length > 0;
        var method = preflight ? requestedMethod.ToUpperInvariant() : request.Method;
        var open = OpenRoutes.Contains($"{method} {request.Path.Value?.TrimEnd('/')}");

        if (preflight)
        {
            if (origin is null || !(open || registry.IsPaired(origin)))
            {
                await Deny(ctx, StatusCodes.Status403Forbidden, "Сайт не спарено з агентом");
                return;
            }
            AllowOrigin(response, origin);
            response.Headers.AccessControlAllowMethods = "GET, POST, DELETE";
            response.Headers.AccessControlAllowHeaders = "Authorization, Content-Type";
            response.Headers.AccessControlMaxAge = "600";
            // Chrome's old Private Network Access preflight; harmless where unused (LNA is a permission now).
            if (request.Headers.ContainsKey("Access-Control-Request-Private-Network"))
                response.Headers["Access-Control-Allow-Private-Network"] = "true";
            response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        if (open)
        {
            if (origin is not null)
                AllowOrigin(response, origin);
            await next(ctx);
            return;
        }

        if (origin is null || !registry.IsPaired(origin))
        {
            await Deny(ctx, StatusCodes.Status403Forbidden, "Сайт не спарено з агентом");
            return;
        }
        AllowOrigin(response, origin);
        if (!registry.IsValid(origin, BearerToken(request)))
        {
            await Deny(ctx, StatusCodes.Status401Unauthorized, "Недійсний токен — спаруйте сайт з агентом ще раз");
            return;
        }
        await next(ctx);
    }

    public static string? BearerToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        return header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? header[prefix.Length..].Trim() : null;
    }

    private bool HostAllowed(HostString host)
    {
        if (!host.HasValue || host.Port != options.Port)
            return false;
        return host.Host is "127.0.0.1" or "localhost" or "[::1]";
    }

    private static void AllowOrigin(HttpResponse response, string origin)
    {
        response.Headers.AccessControlAllowOrigin = origin;
        response.Headers.Vary = "Origin";
    }

    private static Task Deny(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        return ctx.Response.WriteAsync(message);
    }
}
