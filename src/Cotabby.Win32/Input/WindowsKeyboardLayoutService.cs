using System.Runtime.InteropServices;
using Cotabby.Core.Input;

namespace Cotabby.Win32.Input;

/// <summary>
/// Tracks and switches the foreground window's Win32 keyboard layout using HKL handles and
/// <c>WM_INPUTLANGCHANGEREQUEST</c> (matching <c>uriva/retype</c>'s <c>platform_win.rs</c>).
/// </summary>
public sealed class WindowsKeyboardLayoutService : IKeyboardLayoutService
{
    private const uint WmInputLangChangeRequest = 0x0050;
    private const ushort LangEnglish = 0x09;
    private const ushort LangHebrew = 0x0D;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[]? lpList);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public static string? HklToLayoutCode(IntPtr hkl)
    {
        int primaryLangId = (int)((ulong)hkl.ToInt64() & 0x3FFUL);
        return primaryLangId switch
        {
            LangEnglish => "us",
            LangHebrew => "il",
            _ => null,
        };
    }

    public string? GetActiveLayoutCode()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        uint tid = GetWindowThreadProcessId(hwnd, out _);
        if (tid == 0) return null;
        return HklToLayoutCode(GetKeyboardLayout(tid));
    }

    public IReadOnlyList<string> GetInstalledLayoutCodes()
    {
        int count = GetKeyboardLayoutList(0, null);
        if (count <= 0) return ["us"];
        var hkls = new IntPtr[count];
        int got = GetKeyboardLayoutList(count, hkls);
        if (got <= 0) return ["us"];

        var codes = new List<string>(2);
        for (int i = 0; i < got; i++)
        {
            if (HklToLayoutCode(hkls[i]) is { } code && !codes.Contains(code))
            {
                codes.Add(code);
            }
        }
        return codes.Count > 0 ? codes : ["us"];
    }

    public bool SwitchLayout(string targetLayoutCode)
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        IntPtr targetHkl = FindHkl(targetLayoutCode);
        if (targetHkl == IntPtr.Zero) return false;
        return PostMessageW(hwnd, WmInputLangChangeRequest, IntPtr.Zero, targetHkl);
    }

    private static IntPtr FindHkl(string targetLayoutCode)
    {
        int count = GetKeyboardLayoutList(0, null);
        if (count <= 0) return IntPtr.Zero;
        var hkls = new IntPtr[count];
        int got = GetKeyboardLayoutList(count, hkls);
        for (int i = 0; i < got; i++)
        {
            if (string.Equals(HklToLayoutCode(hkls[i]), targetLayoutCode, StringComparison.OrdinalIgnoreCase))
            {
                return hkls[i];
            }
        }
        return IntPtr.Zero;
    }
}
