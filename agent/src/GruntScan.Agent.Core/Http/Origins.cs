namespace GruntScan.Agent.Http;

public static class Origins
{
    /// <summary>
    /// <c>Origin</c> header → <c>scheme://host[:port]</c> (lower case, default port dropped), or
    /// <c>null</c> when it is not an http(s) origin (<c>null</c>, <c>file://</c>, extensions, junk).
    /// </summary>
    public static string? Normalize(string? raw)
    {
        if (raw is null || raw.Trim().Length == 0 || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri))
            return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return null;
        if (!string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "")
            return null;
        var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
        return $"{uri.Scheme}://{uri.IdnHost.ToLowerInvariant()}{port}";
    }
}
