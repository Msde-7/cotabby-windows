using Cotabby.Core.Input;

namespace Cotabby.Core.Correction.Data;

/// <summary>One physical keystroke as observed by the correction input tracker.</summary>
public readonly record struct KeySample
{
    public KeySample()
    {
    }

    /// <summary>Windows virtual key code.</summary>
    public int VirtualKey { get; init; }

    /// <summary>PC/AT set-1 scan code.</summary>
    public int ScanCode { get; init; }

    /// <summary>True for extended keys (E0-prefixed scan codes).</summary>
    public bool IsExtended { get; init; }

    /// <summary>Modifiers held while the key was pressed.</summary>
    public KeyModifiers Modifiers { get; init; }

    /// <summary>The character the key produced, or '\0'.</summary>
    public char Character { get; init; }

    /// <summary>Hook timestamp ticks (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>).</summary>
    public long TimestampTicks { get; init; }

    /// <summary>Layout active when the key was pressed.</summary>
    public string Layout { get; init; } = "";

    /// <summary>True when the system repeated the key while it was held.</summary>
    public bool IsRepeat { get; init; }

    public bool IsShifted => (Modifiers & KeyModifiers.Shift) != 0;
}
