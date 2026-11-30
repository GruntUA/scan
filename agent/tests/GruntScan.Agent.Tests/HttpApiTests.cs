using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GruntScan.Agent.Tests;

/// <summary>Host/Origin checks, CORS, pairing contract (PLAN.md «Контракт з агентом»).</summary>
public sealed class HttpApiTests : IAsyncLifetime
{
    private TestAgent _agent = null!;

    public async Task InitializeAsync() => _agent = await TestAgent.Start();

    public async Task DisposeAsync() => await _agent.DisposeAsync();

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    [Theory]
    [InlineData("evil.example:{port}")]
    [InlineData("127.0.0.1:8080")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.2:{port}")]
    public async Task Rejects_foreign_host(string host)
    {
        var request = TestAgent.Request(HttpMethod.Get, "/status");
        request.Headers.Host = host.Replace("{port}", _agent.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var response = await _agent.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST")]
    [InlineData("[::1]")]
    public async Task Accepts_loopback_names(string name)
    {
        var request = TestAgent.Request(HttpMethod.Get, "/status");
        request.Headers.Host = $"{name}:{_agent.Port}";
        Assert.Equal(HttpStatusCode.OK, (await _agent.Client.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("file://")]
    [InlineData("chrome-extension://abc")]
    [InlineData("https://site.example/path")]
    public async Task Rejects_bad_origin(string origin)
    {
        var response = await _agent.Send(HttpMethod.Get, "/status", origin);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Status_is_open_and_echoes_origin()
    {
        var response = await _agent.Send(HttpMethod.Get, "/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TestAgent.Site, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var body = await Json(response);
        Assert.Equal(AgentInfo.Version, body.GetProperty("version").GetString());
        Assert.False(body.GetProperty("paired").GetBoolean());
    }

    [Fact]
    public async Task Status_without_origin_works_for_diagnostics()
    {
        var response = await _agent.Send(HttpMethod.Get, "/status", origin: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Pairing_flow_gives_a_token_bound_to_the_origin()
    {
        var token = await _agent.Pair();

        var mine = await Json(await _agent.Send(HttpMethod.Get, "/status", token: token));
        Assert.True(mine.GetProperty("paired").GetBoolean());

        // Someone else's page replaying the token is not "paired".
        var stolen = await Json(await _agent.Send(HttpMethod.Get, "/status", TestAgent.OtherSite, token));
        Assert.False(stolen.GetProperty("paired").GetBoolean());

        // The token is not stored in the config, only its hash.
        var config = _agent.Store.Load();
        Assert.DoesNotContain(token, JsonSerializer.Serialize(config));
        Assert.Equal(TestAgent.Site, config.Origins.Single().Origin);
    }

    [Fact]
    public async Task Origin_is_normalized_for_pairing()
    {
        var token = await _agent.Pair("HTTPS://Grunt.Example.gov.ua:443");
        var body = await Json(await _agent.Send(HttpMethod.Get, "/status", TestAgent.Site, token));
        Assert.True(body.GetProperty("paired").GetBoolean());
    }

    [Fact]
    public async Task Pair_requires_origin()
    {
        var response = await _agent.Send(HttpMethod.Post, "/pair", origin: null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_agent.Shown);
    }

    [Fact]
    public async Task Wrong_code_is_4xx_and_right_code_still_works()
    {
        var start = await Json(await _agent.Send(HttpMethod.Post, "/pair"));
        var id = start.GetProperty("pairing_id").GetString();
        var code = _agent.Shown.Single().Code;
        var wrong = code == "000000" ? "111111" : "000000";

        var bad = await _agent.Send(HttpMethod.Post, "/pair/confirm", json: new { pairing_id = id, code = wrong });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("Невірний код", await bad.Content.ReadAsStringAsync());

        var good = await _agent.Send(HttpMethod.Post, "/pair/confirm", json: new { pairing_id = id, code });
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
    }

    [Fact]
    public async Task Other_site_cannot_confirm_someone_elses_pairing()
    {
        var start = await Json(await _agent.Send(HttpMethod.Post, "/pair"));
        var id = start.GetProperty("pairing_id").GetString();
        var code = _agent.Shown.Single().Code;
        var response = await _agent.Send(HttpMethod.Post, "/pair/confirm", TestAgent.OtherSite,
            json: new { pairing_id = id, code });
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Empty(_agent.Store.Load().Origins);
    }

    [Fact]
    public async Task Expired_code_is_gone()
    {
        var start = await Json(await _agent.Send(HttpMethod.Post, "/pair"));
        _agent.Time.Advance(TimeSpan.FromMinutes(3));
        var response = await _agent.Send(HttpMethod.Post, "/pair/confirm",
            json: new { pairing_id = start.GetProperty("pairing_id").GetString(), code = _agent.Shown.Single().Code });
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
    }

    [Fact]
    public async Task Unpair_forgets_the_site()
    {
        var token = await _agent.Pair();
        var response = await _agent.Send(HttpMethod.Delete, "/pair", token: token);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var body = await Json(await _agent.Send(HttpMethod.Get, "/status", token: token));
        Assert.False(body.GetProperty("paired").GetBoolean());
        Assert.Empty(_agent.Store.Load().Origins);
    }

    [Fact]
    public async Task Repairing_revokes_the_old_token()
    {
        var first = await _agent.Pair();
        var second = await _agent.Pair();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _agent.Send(HttpMethod.Get, "/devices", token: first)).StatusCode);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task Protected_routes_need_a_paired_origin_and_its_token()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await _agent.Send(HttpMethod.Get, "/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _agent.Send(HttpMethod.Get, "/devices", origin: null)).StatusCode);

        var token = await _agent.Pair();
        var noToken = await _agent.Send(HttpMethod.Get, "/devices");
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
        // The paired site sees the 401 (CORS allowed) and can pair again.
        Assert.Equal(TestAgent.Site, noToken.Headers.GetValues("Access-Control-Allow-Origin").Single());

        var foreign = await _agent.Send(HttpMethod.Get, "/devices", TestAgent.OtherSite, token);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.False(foreign.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private static HttpRequestMessage Preflight(string path, string method, string origin)
    {
        var request = TestAgent.Request(HttpMethod.Options, path, origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        return request;
    }

    [Theory]
    [InlineData("/status", "GET")]
    [InlineData("/pair/confirm", "POST")]
    public async Task Preflight_for_open_routes_is_allowed_for_any_site(string path, string method)
    {
        var response = await _agent.Client.SendAsync(Preflight(path, method, TestAgent.OtherSite));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(TestAgent.OtherSite, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("Authorization", response.Headers.GetValues("Access-Control-Allow-Headers").Single());
    }

    [Theory]
    [InlineData("/devices", "GET")]
    [InlineData("/pair", "DELETE")]
    [InlineData("/scans", "POST")]
    public async Task Preflight_for_protected_routes_only_for_paired_sites(string path, string method)
    {
        var denied = await _agent.Client.SendAsync(Preflight(path, method, TestAgent.OtherSite));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));

        await _agent.Pair();
        var allowed = await _agent.Client.SendAsync(Preflight(path, method, TestAgent.Site));
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        Assert.Equal(TestAgent.Site, allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task Too_many_pending_pairings_are_refused()
    {
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await _agent.Send(HttpMethod.Post, "/pair", $"https://s{i}.example")).StatusCode);
        var response = await _agent.Send(HttpMethod.Post, "/pair", "https://s9.example");
        Assert.Equal(429, (int)response.StatusCode);
    }

    [Fact]
    public async Task Unknown_route_is_404_and_wrong_method_405()
    {
        var token = await _agent.Pair();
        Assert.Equal(HttpStatusCode.NotFound, (await _agent.Send(HttpMethod.Get, "/nope", token: token)).StatusCode);
        var wrong = await _agent.Send(HttpMethod.Put, "/devices", token: token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, wrong.StatusCode);
    }

    [Fact]
    public async Task Devices_take_an_optional_search_timeout()
    {
        var token = await _agent.Pair();
        Assert.Equal(HttpStatusCode.BadRequest, (await _agent.Send(HttpMethod.Get, "/devices?timeout=soon", token: token)).StatusCode);
        // Out-of-range values are clamped, not refused.
        Assert.Equal(HttpStatusCode.OK, (await _agent.Send(HttpMethod.Get, "/devices?timeout=0", token: token)).StatusCode);
    }

    [Fact]
    public async Task Bad_json_bodies_are_400()
    {
        var start = await _agent.Send(HttpMethod.Post, "/pair");
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var request = TestAgent.Request(HttpMethod.Post, "/pair/confirm");
        request.Content = new StringContent("{ not json", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await _agent.Client.SendAsync(request)).StatusCode);

        var token = await _agent.Pair();
        var scan = TestAgent.Request(HttpMethod.Post, "/scans", token: token);
        scan.Content = new StringContent("[1, 2]", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await _agent.Client.SendAsync(scan)).StatusCode);
    }

    [Fact]
    public async Task Responses_are_not_cached()
    {
        var response = await _agent.Send(HttpMethod.Get, "/status");
        Assert.True(response.Headers.CacheControl?.NoStore);
    }
}
