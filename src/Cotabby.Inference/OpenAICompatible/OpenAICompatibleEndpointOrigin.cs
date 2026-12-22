namespace Cotabby.Inference.OpenAICompatible;

/// <summary>
/// Canonical server identity (scheme, host, effective port) for an OpenAI-compatible endpoint.
/// Ported from <c>FuJacob/cotabby #921</c> (<c>OpenAICompatibleEndpointOrigin</c>).
/// </summary>
public sealed record OpenAICompatibleEndpointOrigin
{
    public string Scheme { get; }
    public string Host { get; }
    public int Port { get; }

    private OpenAICompatibleEndpointOrigin(string scheme, string host, int port)
    {
        Scheme = scheme;
        Host = host;
        Port = port;
    }

    public string Serialized
    {
        get
        {
            string formattedHost = Host.Contains(':') && !Host.StartsWith('[') ? $"[{Host}]" : Host;
            return $"{Scheme}://{formattedHost}:{Port}";
        }
    }

    public static OpenAICompatibleEndpointOrigin? TryCreate(Uri? url)
    {
        if (url is null || !url.IsAbsoluteUri) return null;
        string scheme = url.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https")) return null;
        string host = url.Host.Trim('[', ']').ToLowerInvariant();
        if (host.Length == 0) return null;
        int port = url.IsDefaultPort ? (scheme == "https" ? 443 : 80) : url.Port;
        if (port is <= 0 or > 65535) return null;
        return new OpenAICompatibleEndpointOrigin(scheme, host, port);
    }

    public static OpenAICompatibleEndpointOrigin? TryParse(string? serialized) =>
        Uri.TryCreate(serialized, UriKind.Absolute, out var uri) ? TryCreate(uri) : null;
}

/// <summary>Which endpoint server the user approved by clicking Test Connection / Connect.</summary>
public readonly record struct OpenAICompatibleOriginApproval(string? ApprovedOrigin)
{
    public const string NoneRecord = "none";

    public static OpenAICompatibleOriginApproval NothingApproved => new((string?)null);

    public static OpenAICompatibleOriginApproval Approved(OpenAICompatibleEndpointOrigin origin) =>
        new(origin.Serialized);

    public string Record => ApprovedOrigin ?? NoneRecord;

    public static OpenAICompatibleOriginApproval FromRecord(string? record)
    {
        if (string.IsNullOrWhiteSpace(record) || string.Equals(record.Trim(), NoneRecord, StringComparison.OrdinalIgnoreCase))
        {
            return NothingApproved;
        }
        return OpenAICompatibleEndpointOrigin.TryParse(record.Trim()) is { } origin
            ? Approved(origin)
            : NothingApproved;
    }
}

/// <summary>
/// Pure policy deciding whether an endpoint configuration matches the DPAPI-stored approved server
/// and handling one-shot adoption for existing endpoint users upgrading to this check (#921).
/// </summary>
public static class OpenAICompatibleOriginApprovalPolicy
{
    public static bool Allows(
        OpenAICompatibleEndpointConfiguration configuration,
        OpenAICompatibleOriginApproval approval)
    {
        if (approval.ApprovedOrigin is null) return false;
        var configured = OpenAICompatibleEndpointOrigin.TryCreate(configuration.BaseUrl);
        return configured is not null
            && string.Equals(configured.Serialized, approval.ApprovedOrigin, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// On the first launch with origin approval (no stored record yet), an existing user already
    /// configured for the Endpoint engine adopts their current server once. Everyone else starts
    /// with nothing approved.
    /// </summary>
    public static OpenAICompatibleOriginApproval ResolveStartup(
        string? storedRecord,
        bool endpointEngineSelected,
        OpenAICompatibleEndpointSettings settings,
        out bool shouldPersist)
    {
        if (storedRecord is not null)
        {
            shouldPersist = false;
            return OpenAICompatibleOriginApproval.FromRecord(storedRecord);
        }
        shouldPersist = true;
        if (endpointEngineSelected)
        {
            try
            {
                var config = new OpenAICompatibleEndpointConfiguration(settings);
                if (OpenAICompatibleEndpointOrigin.TryCreate(config.BaseUrl) is { } origin)
                {
                    return OpenAICompatibleOriginApproval.Approved(origin);
                }
            }
            catch (OpenAICompatibleEndpointException)
            {
            }
        }
        return OpenAICompatibleOriginApproval.NothingApproved;
    }
}
