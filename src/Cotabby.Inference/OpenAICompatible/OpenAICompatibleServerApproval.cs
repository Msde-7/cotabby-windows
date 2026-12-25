using Cotabby.Core.Suggestions;

namespace Cotabby.Inference.OpenAICompatible;

/// <summary>
/// Remembers the one server the user approved with Connect. Typed text and the API key go only
/// there, so a changed address, whether mistyped or edited in the settings file, sends nothing
/// until the user confirms it.
/// </summary>
public sealed class OpenAICompatibleServerApproval(IOpenAICompatibleCredentialStore store)
{
    /// <summary>
    /// The record for no approved server. It differs from a missing record, which means the
    /// approval has never been set up and the server already in use can be adopted.
    /// </summary>
    public const string NothingApproved = "none";

    private volatile string _record = NothingApproved;

    public bool Allows(OpenAICompatibleEndpointConfiguration configuration) => configuration.Server == _record;

    /// <summary>
    /// Loads the approval at startup. The first run after an update from a version without
    /// approvals adopts the configured server when the endpoint is in use, so a working endpoint
    /// keeps working. When the record cannot be read this throws, and nothing is approved or written.
    /// </summary>
    public void Restore(OpenAICompatibleEndpointSettings settings, bool endpointInUse)
    {
        if (store.ReadApprovedServer() is { } saved)
        {
            _record = saved;
            return;
        }
        _record = endpointInUse ? ServerOf(settings) ?? NothingApproved : NothingApproved;
        store.SaveApprovedServer(_record);
    }

    /// <summary>Approves the server. When the record cannot be saved this throws and changes nothing.</summary>
    public void Approve(OpenAICompatibleEndpointConfiguration configuration)
    {
        store.SaveApprovedServer(configuration.Server);
        _record = configuration.Server;
    }

    /// <summary>Withdraws the approval, for this run even when the record cannot be saved.</summary>
    public void Withdraw()
    {
        _record = NothingApproved;
        store.SaveApprovedServer(NothingApproved);
    }

    private static string? ServerOf(OpenAICompatibleEndpointSettings settings)
    {
        try
        {
            return new OpenAICompatibleEndpointConfiguration(settings).Server;
        }
        catch (OpenAICompatibleEndpointException)
        {
            return null;
        }
    }
}
