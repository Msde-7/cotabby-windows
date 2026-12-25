namespace Cotabby.Core.Focus;

/// <summary>
/// Keeps a field secure once it was seen secure, until another field is read. A page can turn the
/// same password input into plain text with a "show password" button, and what it reveals is no
/// less secret. Not thread safe; the caller serializes access.
/// </summary>
public sealed class SecureFieldMemory
{
    private string? _secureFieldId;

    /// <summary>Whether to treat the field as secure, given whether this read of it looks secure.</summary>
    public bool Judge(string fieldId, bool looksSecure)
    {
        if (looksSecure) _secureFieldId = fieldId;
        else if (fieldId != _secureFieldId) _secureFieldId = null;
        return _secureFieldId is not null;
    }
}
