using System.Globalization;
using GruntScan.Agent.Config;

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
public sealed class LoopbackGuard(OriginRegistry registry, Func<int> port)
{
    private static readonly string[] OpenRoutes = ["GET /status", "POST /pair", "POST /pair/confirm"];

    /// <summary>
    /// <c>null</c> — go on to the endpoint; otherwise the answer (a denial or the preflight's).
    /// Sets <see cref="AgentRequest.Origin"/> and <see cref="AgentRequest.AllowedOrigin"/>.
    /// </summary>
    public AgentResponse? Check(AgentRequest request)
    {
        if (!HostAllowed(request.Header("Host")))
            return Deny(StatusCodes.Status403Forbidden, "Недозволений Host");

        string? origin = null;
        var rawOrigin = request.Header("Origin");
        if (rawOrigin.Length > 0)
        {
            origin = Origins.Normalize(rawOrigin);
            if (origin is null)
                return Deny(StatusCodes.Status403Forbidden, "Недозволений Origin");
        }
        request.Origin = origin;

        var requestedMethod = request.Header("Access-Control-Request-Method");
        var preflight = request.Method == "OPTIONS" && requestedMethod.Length > 0;
        var method = preflight ? requestedMethod.ToUpperInvariant() : request.Method;
        var path = request.Path.Length > 1 ? request.Path.TrimEnd('/') : request.Path;
        var open = OpenRoutes.Contains($"{method} {path}");

        if (preflight)
        {
            if (origin is null || !(open || registry.IsPaired(origin)))
                return Deny(StatusCodes.Status403Forbidden, "Сайт не спарено з агентом");
            request.AllowedOrigin = origin;
            var response = AgentResponse.Empty(StatusCodes.Status204NoContent);
            response.Headers["Access-Control-Allow-Methods"] = "GET, POST, DELETE";
            response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type";
            response.Headers["Access-Control-Max-Age"] = "600";
            // Chrome's old Private Network Access preflight; harmless where unused (LNA is a permission now).
            if (request.Headers.ContainsKey("Access-Control-Request-Private-Network"))
                response.Headers["Access-Control-Allow-Private-Network"] = "true";
            return response;
        }

        if (open)
        {
            request.AllowedOrigin = origin;
            return null;
        }

        if (origin is null || !registry.IsPaired(origin))
            return Deny(StatusCodes.Status403Forbidden, "Сайт не спарено з агентом");
        request.AllowedOrigin = origin;
        if (!registry.IsValid(origin, BearerToken(request)))
            return Deny(StatusCodes.Status401Unauthorized, "Недійсний токен — спаруйте сайт з агентом ще раз");
        return null;
    }

    public static string? BearerToken(AgentRequest request)
    {
        var header = request.Header("Authorization");
        const string prefix = "Bearer ";
        return header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? header.Substring(prefix.Length).Trim() : null;
    }

    private bool HostAllowed(string host)
    {
        // host:port, [v6]:port
        var colon = host.LastIndexOf(':');
        if (colon <= 0 || host.EndsWith("]", StringComparison.Ordinal))
            return false;
        if (!int.TryParse(host.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var p) || p != port())
            return false;
        return host.Substring(0, colon).ToLowerInvariant() is "127.0.0.1" or "localhost" or "[::1]";
    }

    private static AgentResponse Deny(int status, string message) => AgentResponse.Text(status, message);
}
