using System.IO;
using System.Security.Cryptography;
using System.Text;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Win32.Security;

/// <summary>
/// Stores the optional endpoint bearer token in a file encrypted with DPAPI for the current
/// Windows user. The token never reaches the settings file or the logs. The approved server is
/// kept beside it the same way, so editing the settings file cannot point the token elsewhere.
/// </summary>
public sealed class DpapiOpenAICompatibleCredentialStore(string? filePath = null) : IOpenAICompatibleCredentialStore
{
    private readonly string _filePath = filePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Cotabby",
        "endpoint-credential.bin");

    private string ApprovedServerPath => Path.Combine(Path.GetDirectoryName(_filePath)!, "endpoint-approved-server.bin");

    public string? ReadApiKey() => Read(_filePath);

    public void SaveApiKey(string? apiKey)
    {
        if (apiKey?.Trim() is not { Length: > 0 } key)
        {
            DeleteApiKey();
            return;
        }

        Write(_filePath, key);
    }

    public void DeleteApiKey()
    {
        if (File.Exists(_filePath)) File.Delete(_filePath);
    }

    public string? ReadApprovedServer() => Read(ApprovedServerPath);

    public void SaveApprovedServer(string record) => Write(ApprovedServerPath, record);

    private static string? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plain);
    }

    // A torn write would leave a file DPAPI cannot decrypt, losing what was saved.
    private static void Write(string path, string value) => AtomicFile.WriteAllBytes(
        path, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
}
