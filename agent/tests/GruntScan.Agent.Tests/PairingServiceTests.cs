using GruntScan.Agent.Config;
using GruntScan.Agent.Pairing;
using Microsoft.Extensions.Time.Testing;

namespace GruntScan.Agent.Tests;

public sealed class PairingServiceTests
{
    private const string Site = "https://grunt.example";
    private readonly FakeTimeProvider _time = new();
    private readonly OriginRegistry _registry;
    private readonly PairingService _pairing;
    private readonly List<(PairingRequest Request, PairingEnd End)> _ended = [];

    public PairingServiceTests()
    {
        _registry = new OriginRegistry(new MemoryConfigStore(), _time);
        _pairing = new PairingService(_registry, _time);
        _pairing.Ended += (r, e) => _ended.Add((r, e));
    }

    [Fact]
    public void Code_is_six_digits()
    {
        var request = _pairing.Start(Site)!;
        Assert.Matches("^[0-9]{6}$", request.Code);
        Assert.Equal(_time.GetUtcNow() + PairingService.Lifetime, request.ExpiresAt);
    }

    [Fact]
    public void Confirm_pairs_and_ends_once()
    {
        var request = _pairing.Start(Site)!;
        var (result, token) = _pairing.Confirm(Site, request.Id, $" {request.Code} ");
        Assert.Equal(ConfirmResult.Ok, result);
        Assert.True(_registry.IsValid(Site, token));
        Assert.Equal([(request, PairingEnd.Confirmed)], _ended);
        Assert.Equal(ConfirmResult.NotFound, _pairing.Confirm(Site, request.Id, request.Code).Result);
    }

    [Fact]
    public void Wrong_codes_burn_the_pairing()
    {
        var request = _pairing.Start(Site)!;
        var wrong = request.Code == "000000" ? "111111" : "000000";
        for (var i = 0; i < PairingService.MaxAttempts; i++)
            Assert.Equal(ConfirmResult.WrongCode, _pairing.Confirm(Site, request.Id, wrong).Result);
        Assert.Equal(ConfirmResult.NotFound, _pairing.Confirm(Site, request.Id, request.Code).Result);
        Assert.Equal(PairingEnd.TooManyAttempts, _ended.Single().End);
        Assert.False(_registry.IsPaired(Site));
    }

    [Fact]
    public void New_pairing_of_the_same_site_replaces_the_old()
    {
        var first = _pairing.Start(Site)!;
        var second = _pairing.Start(Site)!;
        Assert.Equal([(first, PairingEnd.Replaced)], _ended);
        Assert.Equal(ConfirmResult.NotFound, _pairing.Confirm(Site, first.Id, first.Code).Result);
        Assert.Equal(ConfirmResult.Ok, _pairing.Confirm(Site, second.Id, second.Code).Result);
    }

    [Fact]
    public void Expiry_is_reported()
    {
        var request = _pairing.Start(Site)!;
        _time.Advance(PairingService.Lifetime);
        Assert.Empty(_pairing.PendingRequests);
        Assert.Equal([(request, PairingEnd.Expired)], _ended);
    }

    [Fact]
    public void Cancel_from_the_window()
    {
        var request = _pairing.Start(Site)!;
        _pairing.Cancel(request.Id);
        Assert.Equal(ConfirmResult.NotFound, _pairing.Confirm(Site, request.Id, request.Code).Result);
        Assert.Equal(PairingEnd.Cancelled, _ended.Single().End);
    }
}
