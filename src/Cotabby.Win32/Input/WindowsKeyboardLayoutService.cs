using System.Diagnostics;
using System.Runtime.InteropServices;
using Cotabby.Core.Correction.Data;
using Cotabby.Core.Input;
using static Cotabby.Win32.Interop.NativeMethods;

namespace Cotabby.Win32.Input;

/// <summary>
/// Win32 implementation of <see cref="IKeyboardLayoutService"/>: enumerates installed HKLs with
/// <c>GetKeyboardLayoutList</c>, reads the foreground thread's layout with
/// <c>GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow()))</c>, and switches with
/// <c>PostMessageW(WM_INPUTLANGCHANGEREQUEST, targetHkl)</c> exactly like retype's
/// <c>platform_win.py</c>. Only layouts known to <see cref="LayoutCodes"/> (US English and Hebrew)
/// are reported; other installed layouts are ignored so the engine never switches to or from an
/// unknown layout on its own.
/// </summary>
public sealed class WindowsKeyboardLayoutService : IKeyboardLayoutService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(4);
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(15);

    public IReadOnlyList<string> InstalledLayouts
    {
        get
        {
            var result = new List<string>();
            foreach (IntPtr hkl in EnumerateHkls())
            {
                if (LayoutCodes.FromHkl(hkl) is { } layout && !result.Contains(layout)) result.Add(layout);
            }
            return result;
        }
    }

    public string? CurrentLayout
    {
        get
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            uint thread = GetWindowThreadProcessId(hwnd, out _);
            IntPtr hkl = GetKeyboardLayout(thread);
            return LayoutCodes.FromHkl(hkl);
        }
    }

    public bool SwitchTo(string layout, TimeSpan timeout, CancellationToken ct)
    {
        if (CurrentLayout == layout) return true;
        IntPtr targetHkl = IntPtr.Zero;
        foreach (IntPtr hkl in EnumerateHkls())
        {
            if (LayoutCodes.FromHkl(hkl) == layout)
            {
                targetHkl = hkl;
                break;
            }
        }
        if (targetHkl == IntPtr.Zero) return false;
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        if (!PostMessage(hwnd, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, targetHkl)) return false;

        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            if (CurrentLayout == layout)
            {
                if (SettleDelay > TimeSpan.Zero) Thread.Sleep(SettleDelay);
                return CurrentLayout == layout;
            }
            Thread.Sleep(PollInterval);
        }
        return CurrentLayout == layout;
    }

    /// <summary>Installed HKLs in enumeration order.</summary>
    internal static List<IntPtr> EnumerateHkls()
    {
        var result = new List<IntPtr>();
        int count = GetKeyboardLayoutList(0, IntPtr.Zero);
        if (count <= 0) return result;
        IntPtr buffer = Marshal.AllocHGlobal(count * IntPtr.Size);
        try
        {
            int got = GetKeyboardLayoutList(count, buffer);
            for (int i = 0; i < got; i++)
            {
                result.Add(Marshal.ReadIntPtr(buffer, i * IntPtr.Size));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return result;
    }
}
