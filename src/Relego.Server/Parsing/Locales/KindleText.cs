namespace Relego.Server.Parsing.Locales;

/// <summary>Text normalization shared by the readers of localized Kindle headers.</summary>
internal static class KindleText
{
    /// <summary>
    /// Rewrites decimal digits of other scripts, such as full-width or Arabic-Indic digits, as ASCII
    /// digits, so every reader handles numbers one way.
    /// </summary>
    /// <param name="text">Text to normalize.</param>
    /// <returns>The text with ASCII digits; the same instance when it had no other digits.</returns>
    public static string ToAsciiDigits(string text)
    {
        if (!text.Any(IsNonAsciiDigit))
            return text;

        return string.Create(text.Length, text, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                var character = source[index];
                span[index] = IsNonAsciiDigit(character)
                    ? (char)('0' + (int)char.GetNumericValue(character))
                    : character;
            }
        });
    }

    /// <summary>
    /// Whether a letter belongs to a script written with spaces between words, so a keyword must
    /// stand alone. Chinese and Japanese, written without spaces, have no word boundary to respect.
    /// </summary>
    /// <param name="character">Character to test.</param>
    /// <returns><c>true</c> for a letter of a spaced script.</returns>
    public static bool IsSpacedLetter(char character) => char.IsLetter(character) && character < '\u2E80';

    private static bool IsNonAsciiDigit(char character) => char.IsDigit(character) && !char.IsAsciiDigit(character);
}
