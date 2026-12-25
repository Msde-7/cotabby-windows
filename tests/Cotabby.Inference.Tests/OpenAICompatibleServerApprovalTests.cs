using Cotabby.Inference.OpenAICompatible;

namespace Cotabby.Inference.Tests;

public class OpenAICompatibleServerApprovalTests
{
    private const string LanServer = "http://192.168.1.50:8000";

    private readonly InMemoryCredentialStore _store = new();

    private static OpenAICompatibleEndpointSettings Settings(string baseUrl) =>
        new(baseUrl, "m", OpenAICompatibleApiMode.ChatCompletions);

    private static OpenAICompatibleEndpointConfiguration Configuration(string baseUrl) => new(Settings(baseUrl));

    private OpenAICompatibleServerApproval Restored(string baseUrl, bool endpointInUse)
    {
        var approval = new OpenAICompatibleServerApproval(_store);
        approval.Restore(Settings(baseUrl), endpointInUse);
        return approval;
    }

    [Theory]
    [InlineData("https://Models.Example.com/v1", "https://models.example.com:443")]
    [InlineData("http://localhost/v1", "http://localhost:80")]
    [InlineData("http://127.0.0.1:11434", "http://127.0.0.1:11434")]
    [InlineData("http://[FD00::1]:8000/v1", "http://[fd00::1]:8000")]
    public void Server_IsTheSameForEverySpellingOfAnAddress(string baseUrl, string expected) =>
        Assert.Equal(expected, Configuration(baseUrl).Server);

    [Theory]
    [InlineData("https://models.example.com/v1", true)]
    [InlineData("HTTPS://Models.Example.com:443/custom/v1/", true)]
    [InlineData("https://other.example.com/v1", false)]
    [InlineData("https://models.example.com:8443/v1", false)]
    [InlineData("https://models.example.com.other.example/v1", false)]
    public void Allows_OnlyTheApprovedServer(string baseUrl, bool expected)
    {
        var approval = new OpenAICompatibleServerApproval(_store);
        Assert.False(approval.Allows(Configuration(baseUrl)));

        approval.Approve(Configuration("https://models.example.com/v1"));

        Assert.Equal(expected, approval.Allows(Configuration(baseUrl)));
    }

    [Fact]
    public void Allows_NeedsANewApprovalWhenOnlyTheSchemeChanges()
    {
        var approval = new OpenAICompatibleServerApproval(_store);
        approval.Approve(Configuration("http://10.0.0.5:8000/v1"));

        Assert.False(approval.Allows(Configuration("https://10.0.0.5:8000/v1")));
    }

    [Fact]
    public void Restore_AdoptsTheServerOfAnEndpointInUseOnlyOnce()
    {
        Assert.True(Restored(LanServer + "/v1/", endpointInUse: true).Allows(Configuration(LanServer)));
        Assert.Equal(LanServer, _store.ApprovedServer);

        var relaunched = Restored("https://models.example.com/v1", endpointInUse: true);

        Assert.False(relaunched.Allows(Configuration("https://models.example.com/v1")));
        Assert.True(relaunched.Allows(Configuration(LanServer)));
    }

    [Fact]
    public void Restore_ApprovesNothingForSomeoneWhoDoesNotUseTheEndpoint()
    {
        Restored(LanServer, endpointInUse: false);
        Assert.Equal("none", _store.ApprovedServer);

        // Choosing the endpoint later, such as by editing the settings file, is not an approval.
        Assert.False(Restored(LanServer, endpointInUse: true).Allows(Configuration(LanServer)));
    }

    [Fact]
    public void Restore_NeverAdoptsAnAddressCotabbyRefuses()
    {
        Restored("http://models.example.com/v1", endpointInUse: true);

        Assert.Equal("none", _store.ApprovedServer);
    }

    [Fact]
    public void Restore_ApprovesAndWritesNothingWhenTheRecordCannotBeRead()
    {
        _store.ApprovedServer = "https://models.example.com:443";
        _store.ApprovalFails = true;
        var approval = new OpenAICompatibleServerApproval(_store);

        Assert.Throws<IOException>(() => approval.Restore(Settings(LanServer), endpointInUse: true));

        Assert.False(approval.Allows(Configuration(LanServer)));
        Assert.Equal("https://models.example.com:443", _store.ApprovedServer);
    }

    [Fact]
    public void Approve_ChangesNothingWhenTheRecordCannotBeSaved()
    {
        var approval = new OpenAICompatibleServerApproval(_store);
        approval.Approve(Configuration(LanServer));
        _store.ApprovalFails = true;

        Assert.Throws<IOException>(() => approval.Approve(Configuration("https://models.example.com")));

        Assert.True(approval.Allows(Configuration(LanServer)));
        Assert.False(approval.Allows(Configuration("https://models.example.com")));
    }

    [Fact]
    public void Withdraw_HoldsForThisRunEvenWhenTheRecordCannotBeSaved()
    {
        var approval = new OpenAICompatibleServerApproval(_store);
        approval.Approve(Configuration(LanServer));
        _store.ApprovalFails = true;

        Assert.Throws<IOException>(approval.Withdraw);
        Assert.False(approval.Allows(Configuration(LanServer)));

        _store.ApprovalFails = false;
        approval.Withdraw();
        Assert.Equal("none", _store.ApprovedServer);
    }
}
