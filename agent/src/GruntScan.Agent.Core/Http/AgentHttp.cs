using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace GruntScan.Agent.Http;

/// <summary>The status codes the agent answers with.</summary>
public static class StatusCodes
{
    public const int Status200OK = 200;
    public const int Status202Accepted = 202;
    public const int Status204NoContent = 204;
    public const int Status400BadRequest = 400;
    public const int Status401Unauthorized = 401;
    public const int Status403Forbidden = 403;
    public const int Status404NotFound = 404;
    public const int Status405MethodNotAllowed = 405;
    public const int Status408RequestTimeout = 408;
    public const int Status409Conflict = 409;
    public const int Status410Gone = 410;
    public const int Status413PayloadTooLarge = 413;
    public const int Status429TooManyRequests = 429;
    public const int Status431RequestHeaderFieldsTooLarge = 431;
    public const int Status500InternalServerError = 500;
    public const int Status501NotImplemented = 501;
    public const int Status502BadGateway = 502;
    public const int Status505HttpVersionNotsupported = 505;

    public static string Reason(int status) => status switch
    {
        200 => "OK",
        202 => "Accepted",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        408 => "Request Timeout",
        409 => "Conflict",
        410 => "Gone",
        413 => "Content Too Large",
        429 => "Too Many Requests",
        431 => "Request Header Fields Too Large",
        500 => "Internal Server Error",
        501 => "Not Implemented",
        502 => "Bad Gateway",
        505 => "HTTP Version Not Supported",
        _ => "Status",
    };
}

/// <summary>One parsed HTTP request (the whole body is already read — it is small).</summary>
public sealed class AgentRequest
{
    internal AgentRequest(
        string method, string path, IReadOnlyDictionary<string, string> query,
        IReadOnlyDictionary<string, string> headers, byte[] body)
    {
        Method = method;
        Path = path;
        Query = query;
        Headers = headers;
        Body = body;
    }

    public string Method { get; }

    /// <summary>The path as sent (still percent-encoded), without the query.</summary>
    public string Path { get; }

    /// <summary>Decoded query parameters; the first value wins when one repeats.</summary>
    public IReadOnlyDictionary<string, string> Query { get; }

    /// <summary>Case-insensitive; a repeated header's values are joined with <c>", "</c>.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    public byte[] Body { get; }

    /// <summary>Normalized <c>Origin</c>, set by <see cref="LoopbackGuard"/>; <c>null</c> when not sent.</summary>
    public string? Origin { get; internal set; }

    /// <summary>The origin the response lets read it (CORS), set by <see cref="LoopbackGuard"/>.</summary>
    internal string? AllowedOrigin { get; set; }

    public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : "";

    public string? QueryValue(string name) => Query.TryGetValue(name, out var value) ? value : null;
}

public sealed class AgentResponse
{
    public int Status { get; set; } = StatusCodes.Status200OK;

    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public byte[] Body { get; set; } = [];

    public static AgentResponse Empty(int status) => new() { Status = status };

    public static AgentResponse Text(int status, string text)
    {
        var response = new AgentResponse { Status = status, Body = Encoding.UTF8.GetBytes(text) };
        response.Headers["Content-Type"] = "text/plain; charset=utf-8";
        return response;
    }

    public static AgentResponse Json<T>(int status, T value, JsonTypeInfo<T> type)
    {
        var response = new AgentResponse { Status = status, Body = JsonSerializer.SerializeToUtf8Bytes(value, type) };
        response.Headers["Content-Type"] = "application/json; charset=utf-8";
        return response;
    }

    public static AgentResponse Json<T>(T value, JsonTypeInfo<T> type) => Json(StatusCodes.Status200OK, value, type);

    /// <param name="fileName">Sent as a download with this name when given.</param>
    public static AgentResponse Bytes(byte[] body, string contentType, string? fileName = null)
    {
        var response = new AgentResponse { Body = body };
        response.Headers["Content-Type"] = contentType;
        if (fileName is not null)
            response.Headers["Content-Disposition"] = $"attachment; filename=\"{fileName}\"";
        return response;
    }
}
