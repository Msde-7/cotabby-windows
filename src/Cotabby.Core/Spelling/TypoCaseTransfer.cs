using System.Globalization;
using Cotabby.Core.Text;

namespace Cotabby.Core.Spelling;

/// <summary>
/// Copies a typo's capitalization onto its correction. Dictionaries hold lowercase words, so
/// without this a typo like <c>Teh</c> would be fixed to a lowercase <c>the</c>.
/// </summary>
public static class TypoCaseTransfer
{
    /// <summary>
    /// Returns <paramref name="correction"/> recased like <paramref name="source"/>. An all
    /// uppercase source of more than one letter uppercases the correction, a leading capital
    /// capitalizes its first letter, and anything else leaves it unchanged. Letters are
    /// cased by the rules of <paramref name="culture"/>, or invariantly when it is null.
    /// </summary>
    public static string Apply(string source, string correction, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        var sourceLetters = new GraphemeString(source).Where(c => c.IsLetter).ToArray();
        if (correction.Length == 0 || sourceLetters.Length == 0) return correction;

        if (sourceLetters.Length > 1 && sourceLetters.All(IsUppercase))
        {
            return Uppercased(correction, culture);
        }
        if (IsUppercase(sourceLetters[0]))
        {
            int first = new GraphemeString(correction).Offset(1);
            return Uppercased(correction[..first], culture) + correction[first..];
        }
        return correction;
    }

    /// <summary>
    /// Cased and unchanged by uppercasing, judged on the whole grapheme. <see cref="Grapheme.IsUppercase"/>
    /// reads the category of the first scalar instead, and the two disagree on about 500 scalars.
    /// Turkish case rules agree with the invariant ones here, except that those give İ no lowercase.
    /// </summary>
    internal static bool IsUppercase(Grapheme character)
    {
        var culture = SpellingDictionaryLanguage.Turkish.CaseCulture();
        var text = character.ToString();
        return text.ToUpper(culture) == text && text.ToLower(culture) != text;
    }

    /// <summary>
    /// Uppercasing maps one scalar to one scalar and leaves ß alone. Swift expands it
    /// to SS, and German is a bundled dictionary, so that one expansion is applied here.
    /// </summary>
    internal static string Uppercased(string text, CultureInfo culture) => text.ToUpper(culture).Replace("ß", "SS");
}
