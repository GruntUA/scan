using System.Globalization;

namespace GruntScan.Agent.Http;

/// <summary>Values of a route's <c>{name}</c> segments (decoded).</summary>
public sealed class RouteValues(Dictionary<string, string> values)
{
    public string this[string name] => values[name];

    /// <summary>A <c>{name:int}</c> segment (the route matched only if it parses).</summary>
    public int Int(string name) => int.Parse(values[name], NumberStyles.None, CultureInfo.InvariantCulture);
}

/// <summary>
/// Method + path template → handler. Templates: literal segments, <c>{name}</c>, <c>{name:int}</c>.
/// Unknown path → 404, known path with another method → 405.
/// </summary>
public sealed class Router
{
    public delegate Task<AgentResponse> Handler(AgentRequest request, RouteValues values, CancellationToken cancel);

    private sealed record Route(string Method, string[] Segments, Handler Handler);

    private readonly List<Route> _routes = [];

    public void Map(string method, string template, Handler handler) =>
        _routes.Add(new Route(method, Split(template), handler));

    public void Map(string method, string template, Func<AgentRequest, RouteValues, AgentResponse> handler) =>
        Map(method, template, (request, values, _) => Task.FromResult(handler(request, values)));

    public Task<AgentResponse> Dispatch(AgentRequest request, CancellationToken cancel)
    {
        string[] path;
        try
        {
            path = Split(request.Path).Select(Uri.UnescapeDataString).ToArray();
        }
        catch (UriFormatException)
        {
            return Task.FromResult(AgentResponse.Empty(StatusCodes.Status400BadRequest));
        }
        var allowed = new List<string>();
        foreach (var route in _routes)
        {
            var values = Match(route.Segments, path);
            if (values is null)
                continue;
            if (route.Method == request.Method)
                return route.Handler(request, new RouteValues(values), cancel);
            allowed.Add(route.Method);
        }
        if (allowed.Count == 0)
            return Task.FromResult(AgentResponse.Empty(StatusCodes.Status404NotFound));
        var response = AgentResponse.Empty(StatusCodes.Status405MethodNotAllowed);
        response.Headers["Allow"] = string.Join(", ", allowed.Distinct());
        return Task.FromResult(response);
    }

    private static string[] Split(string path) => path.Split(['/'], StringSplitOptions.RemoveEmptyEntries);

    private static Dictionary<string, string>? Match(string[] template, string[] path)
    {
        if (template.Length != path.Length)
            return null;
        var values = new Dictionary<string, string>();
        for (var i = 0; i < template.Length; i++)
        {
            var t = template[i];
            if (t.StartsWith("{", StringComparison.Ordinal) && t.EndsWith("}", StringComparison.Ordinal))
            {
                var spec = t.Substring(1, t.Length - 2).Split(':');
                if (path[i].Length == 0)
                    return null;
                if (spec.Length == 2 && spec[1] == "int"
                    && !int.TryParse(path[i], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    return null;
                values[spec[0]] = path[i];
            }
            else if (!string.Equals(t, path[i], StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }
        return values;
    }
}
