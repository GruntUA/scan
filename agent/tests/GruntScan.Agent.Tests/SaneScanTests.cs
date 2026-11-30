using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GruntScan.Agent.Tests;

/// <summary>
/// Real scanning through NAPS2.Sdk against SANE's virtual "test" backend
/// (SANE_CONFIG_DIR is set by the generated runsettings, see the csproj).
/// </summary>
[Trait("Category", "Sane")]
public sealed class SaneScanTests : IAsyncLifetime
{
    private TestAgent _agent = null!;
    private string _token = null!;

    public async Task InitializeAsync()
    {
        _agent = await TestAgent.Start();
        _token = await _agent.Pair();
    }

    public async Task DisposeAsync() => await _agent.DisposeAsync();

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, object? json = null) =>
        _agent.Send(method, path, token: _token, json: json);

    private static readonly object Fast = new { driver = "sane", device_id = "test:0", dpi = 50, color = "gray", source = "flatbed" };

    private async Task<string> StartScan(object? body = null)
    {
        var response = await Send(HttpMethod.Post, "/scans", body ?? Fast);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task<JsonElement> WaitDone(string id)
    {
        for (var i = 0; i < 300; i++)
        {
            var job = await (await Send(HttpMethod.Get, $"/scans/{id}")).Content.ReadFromJsonAsync<JsonElement>();
            if (job.GetProperty("state").GetString() != "scanning")
                return job;
            await Task.Delay(100);
        }
        throw new TimeoutException("scan did not finish");
    }

    [Fact]
    public async Task Lists_sane_test_devices()
    {
        var devices = await (await Send(HttpMethod.Get, "/devices")).Content.ReadFromJsonAsync<JsonElement>();
        var ids = devices.EnumerateArray().Select(d => d.GetProperty("id").GetString()).ToList();
        Assert.Contains("test:0", ids);
        Assert.All(devices.EnumerateArray(), d => Assert.Equal("sane", d.GetProperty("driver").GetString()));
    }

    [Fact]
    public async Task Diagnose_reports_each_driver()
    {
        var reports = await _agent.Server.Scanner.Diagnose(CancellationToken.None, TimeSpan.FromSeconds(10));
        var sane = Assert.Single(reports);
        Assert.Equal("sane", sane.Driver);
        Assert.Null(sane.Error);
        Assert.Contains(sane.Devices, d => d.Id == "test:0");
    }

    [Fact]
    public async Task Longer_search_still_lists_devices()
    {
        var devices = await (await Send(HttpMethod.Get, "/devices?timeout=10")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("test:0", devices.EnumerateArray().Select(d => d.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Reports_caps()
    {
        var response = await Send(HttpMethod.Get, "/devices/caps?driver=sane&id=test:0");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var caps = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("auto", caps.GetProperty("sources").EnumerateArray().Select(s => s.GetString()));
        Assert.NotEmpty(caps.GetProperty("colors").EnumerateArray());
    }

    [Fact]
    public async Task Scans_pages_into_pdf_and_jpeg()
    {
        var id = await StartScan();
        var job = await WaitDone(id);
        Assert.Equal("ready", job.GetProperty("state").GetString());
        Assert.Equal(1, job.GetProperty("pages").GetInt32());

        var thumb = await Send(HttpMethod.Get, $"/scans/{id}/pages/1/thumb?size=128");
        Assert.Equal("image/jpeg", thumb.Content.Headers.ContentType?.MediaType);
        Assert.Equal([0xFF, 0xD8], (await thumb.Content.ReadAsByteArrayAsync())[..2]);

        // One more page into the same job.
        Assert.Equal(HttpStatusCode.Accepted, (await Send(HttpMethod.Post, $"/scans/{id}/pages")).StatusCode);
        Assert.Equal(2, (await WaitDone(id)).GetProperty("pages").GetInt32());

        var pdf = await Send(HttpMethod.Get, $"/scans/{id}/result?format=pdf");
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync())[..4]));

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Get, $"/scans/{id}/result?format=jpeg")).StatusCode);
        var jpeg = await Send(HttpMethod.Get, $"/scans/{id}/result?format=jpeg&page=2");
        Assert.Equal([0xFF, 0xD8], (await jpeg.Content.ReadAsByteArrayAsync())[..2]);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/scans/{id}/pages/1")).StatusCode);
        Assert.Equal(1, (await WaitDone(id)).GetProperty("pages").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"/scans/{id}/pages/2/thumb")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/scans/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"/scans/{id}")).StatusCode);
    }

    [Fact]
    public async Task Another_site_does_not_see_the_job()
    {
        var id = await StartScan();
        await WaitDone(id);
        var other = await _agent.Pair(TestAgent.OtherSite);
        var response = await _agent.Send(HttpMethod.Get, $"/scans/{id}", TestAgent.OtherSite, other);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"driver":"twain","device_id":"x"}""")]
    [InlineData("""{"driver":"sane"}""")]
    [InlineData("""{"driver":"sane","device_id":"test:0","dpi":5000}""")]
    [InlineData("""{"driver":"sane","device_id":"test:0","color":"pink"}""")]
    [InlineData("""{"driver":"sane","device_id":"test:0","source":"roof"}""")]
    public async Task Rejects_bad_scan_requests(string body)
    {
        var response = await Send(HttpMethod.Post, "/scans", JsonDocument.Parse(body).RootElement);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_device_fails_the_job_with_a_message()
    {
        var id = await StartScan(new { driver = "sane", device_id = "nope:9", dpi = 50 });
        var job = await WaitDone(id);
        Assert.Equal("failed", job.GetProperty("state").GetString());
        Assert.False(string.IsNullOrEmpty(job.GetProperty("error").GetString()));
    }
}
