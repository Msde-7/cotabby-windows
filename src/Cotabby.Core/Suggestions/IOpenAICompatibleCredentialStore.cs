namespace Cotabby.Core.Suggestions;

/// <summary>Narrow credential boundary so the app uses DPAPI while tests use an in-memory fake.</summary>
public interface IOpenAICompatibleCredentialStore
{
    string? ReadApiKey();

    /// <summary>Stores the trimmed key. A null or blank key deletes the stored one.</summary>
    void SaveApiKey(string? apiKey);

    void DeleteApiKey();

    /// <summary>
    /// DPAPI-protected record of the server origin approved with Test Connection / Connect, or
    /// null when no record has been written yet (#921).
    /// </summary>
    string? ReadApprovedOriginRecord() => null;

    void SaveApprovedOriginRecord(string record) { }
}
