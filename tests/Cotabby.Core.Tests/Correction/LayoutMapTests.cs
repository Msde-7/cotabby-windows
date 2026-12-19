using Cotabby.Core.Correction.Data;
using Cotabby.Core.Input;

namespace Cotabby.Core.Tests.Correction;

public class LayoutMapTests
{
    [Fact]
    public void HklPrimaryLanguageMapsOnlyUsAndHebrew()
    {
        Assert.Equal("us", LayoutCodes.FromHkl(new IntPtr(0x04090409))); // en-US
        Assert.Equal("us", LayoutCodes.FromHkl(new IntPtr(0x08090809))); // en-GB
        Assert.Equal("il", LayoutCodes.FromHkl(new IntPtr(0x040D040D))); // he-IL
        Assert.Null(LayoutCodes.FromHkl(new IntPtr(0x04070407))); // de-DE
        Assert.Null(LayoutCodes.FromHkl(new IntPtr(0x04190419))); // ru-RU
        Assert.Null(LayoutCodes.FromHkl(IntPtr.Zero));
        Assert.Equal(0x09, LayoutCodes.LangEnglish);
        Assert.Equal(0x0D, LayoutCodes.LangHebrew);
    }

    [Fact]
    public void LayoutAndLanguageRoundTrip()
    {
        Assert.Equal("en", LayoutCodes.LanguageForLayout("us"));
        Assert.Equal("he", LayoutCodes.LanguageForLayout("il"));
        Assert.Null(LayoutCodes.LanguageForLayout("de"));
        Assert.Equal("us", LayoutCodes.LayoutForLanguage("en"));
        Assert.Equal("il", LayoutCodes.LayoutForLanguage("he"));
        Assert.Null(LayoutCodes.LayoutForLanguage("fr"));
        Assert.Equal(["us", "il"], LayoutCodes.SupportedLayouts);
    }

    [Fact]
    public void PhysicalKeymapRendersSameKeysInBothLayouts()
    {
        // a-k-u-o are the physical keys for shin-lamed-vav-mem = "שלום" in Hebrew.
        var keys = PhysicalKeymap.StringToKeys("akuo", "us")!;
        Assert.Equal("akuo", PhysicalKeymap.Render(keys, "us"));
        Assert.Equal("שלום", PhysicalKeymap.Render(keys, "il"));

        // Hebrew "יקךךם" sits on h-e-l-l-o keys in US.
        var heKeys = PhysicalKeymap.StringToKeys("יקךךם", "il")!;
        Assert.Equal("hello", PhysicalKeymap.Render(heKeys, "us"));
        Assert.Equal("יקךךם", PhysicalKeymap.Render(heKeys, "il"));
    }

    [Fact]
    public void PhysicalKeymapSupportsShiftedCharacters()
    {
        var shifted = new List<KeySample>
        {
            new() { ScanCode = 16, Modifiers = KeyModifiers.Shift, Layout = "us" },
            new() { ScanCode = 3, Modifiers = KeyModifiers.Shift, Layout = "us" },
            new() { ScanCode = 40, Modifiers = KeyModifiers.None, Layout = "us" },
            new() { ScanCode = 51, Modifiers = KeyModifiers.None, Layout = "us" },
        };
        Assert.Equal("Q@',", PhysicalKeymap.Render(shifted, "us"));
        // On the Israeli layout Shift+2 is '@', apostrophe key is ',' and KEY_COMMA is 'ת'.
        Assert.Equal("Q@,ת", PhysicalKeymap.Render(shifted, "il"));
    }

    [Fact]
    public void PhysicalKeymapCoversEveryPrintableKey()
    {
        Assert.Equal(47, PhysicalKeymap.ScanCodes("us").Count);
        Assert.Equal(47, PhysicalKeymap.ScanCodes("il").Count);
        foreach (string layout in new[] { "us", "il" })
        {
            foreach (int scan in PhysicalKeymap.ScanCodes(layout))
            {
                Assert.NotNull(PhysicalKeymap.RenderChar(scan, false, layout));
                Assert.NotNull(PhysicalKeymap.RenderChar(scan, true, layout));
            }
        }
        Assert.Null(PhysicalKeymap.RenderChar(1, false, "us")); // Escape has no character.
        Assert.Equal("", PhysicalKeymap.Render(Array.Empty<KeySample>(), "de"));
    }

    [Fact]
    public void KeyboardEventCarriesOptionalPhysicalMetadataWithDefaults()
    {
        var basic = new KeyboardEvent { Kind = KeyKind.Character, Character = 'a', IsKeyDown = true };
        Assert.Equal(0, basic.ScanCode);
        Assert.False(basic.IsExtended);
        Assert.Equal(0, basic.TimestampTicks);

        var enriched = basic with
        {
            VirtualKey = 0x41, ScanCode = 30, IsExtended = false, TimestampTicks = 12345,
            Modifiers = KeyModifiers.Shift,
        };
        Assert.Equal(30, enriched.ScanCode);
        Assert.Equal(12345, enriched.TimestampTicks);
        Assert.True((enriched.Modifiers & KeyModifiers.Shift) != 0);
    }

    [Fact]
    public void FakeLayoutServiceContractCanBeImplemented()
    {
        var fake = new FakeLayoutService(["us", "il"], "us");
        Assert.Equal("us", fake.CurrentLayout);
        Assert.True(fake.SwitchTo("il", TimeSpan.FromMilliseconds(50), CancellationToken.None));
        Assert.Equal("il", fake.CurrentLayout);
        Assert.False(fake.SwitchTo("de", TimeSpan.FromMilliseconds(50), CancellationToken.None));
        Assert.True(fake.SwitchTo("us", TimeSpan.FromMilliseconds(50), CancellationToken.None));
    }

    private sealed class FakeLayoutService(IReadOnlyList<string> installed, string? current) : IKeyboardLayoutService
    {
        private string? _current = current;

        public IReadOnlyList<string> InstalledLayouts { get; } = installed;

        public string? CurrentLayout => _current;

        public bool SwitchTo(string layout, TimeSpan timeout, CancellationToken ct)
        {
            if (!InstalledLayouts.Contains(layout)) return false;
            _current = layout;
            return true;
        }
    }
}
