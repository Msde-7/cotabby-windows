namespace Cotabby.Core.Correction.Data;

/// <summary>
/// Mapping between Windows keyboard layout handles and the two layouts the neural correction
/// engine knows. Windows packs the primary language ID into the low 10 bits of an HKL.
/// </summary>
public static class LayoutCodes
{
    public const string Us = "us";
    public const string Il = "il";

    /// <summary>Primary language ID of LANG_ENGLISH in an HKL.</summary>
    public const int LangEnglish = 0x09;

    /// <summary>Primary language ID of LANG_HEBREW in an HKL.</summary>
    public const int LangHebrew = 0x0D;

    public static IReadOnlyList<string> SupportedLayouts { get; } = [Us, Il];

    /// <summary>
    /// Maps a Windows HKL to <c>"us"</c> or <c>"il"</c>, or null for any other layout. Only the
    /// primary language ID is consulted, so en-US, en-GB and other English variants all map to
    /// <c>"us"</c>, and any Hebrew variant maps to <c>"il"</c>.
    /// </summary>
    public static string? FromHkl(IntPtr hkl)
    {
        int primary = (int)(hkl.ToInt64() & 0x3FF);
        return FromPrimaryLanguageId(primary);
    }

    public static string? FromPrimaryLanguageId(int primaryLanguageId) => primaryLanguageId switch
    {
        LangEnglish => Us,
        LangHebrew => Il,
        _ => null,
    };

    /// <summary>The ISO 639-1 language of a layout key, or null for an unsupported layout.</summary>
    public static string? LanguageForLayout(string layout) => layout switch
    {
        Us => "en",
        Il => "he",
        _ => null,
    };

    /// <summary>The layout key for an ISO 639-1 language, or null when unsupported.</summary>
    public static string? LayoutForLanguage(string language) => language switch
    {
        "en" => Us,
        "he" => Il,
        _ => null,
    };

    public static string DisplayName(string layout) => layout switch
    {
        Us => "English (US)",
        Il => "Hebrew",
        _ => layout,
    };
}
