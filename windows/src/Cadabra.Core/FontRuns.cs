using System.Text;

namespace Cadabra;

/// <summary>
/// Which parts of a line are Chinese, Japanese or Korean, to be drawn in a font made for them, and which are
/// the rest (Latin letters, digits, ASCII punctuation), drawn in the UI font. One font for a whole line made
/// English look odd in the Chinese font, and the recording bar's timer change font as the first Chinese word came.
/// </summary>
public static class FontRuns
{
    public readonly record struct Run(int Start, int Length, bool Cjk);

    /// <summary>Han, kana, hangul, their punctuation and the full-width forms.</summary>
    public static bool IsCjk(Rune r) => r.Value is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF
        or >= 0xF900 and <= 0xFAFF or >= 0xFE30 and <= 0xFE4F or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF;

    /// <summary>
    /// <paramref name="text"/> in runs of one kind (start and length in UTF-16 code units). Spaces go with the run
    /// before them, so "好的 OK" is one Chinese run "好的 " and one other run "OK".
    /// </summary>
    public static List<Run> Split(string text)
    {
        var runs = new List<Run>();
        int i = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            bool cjk = runs.Count > 0 && Rune.IsWhiteSpace(rune) ? runs[^1].Cjk : IsCjk(rune);
            if (runs.Count > 0 && runs[^1].Cjk == cjk) runs[^1] = runs[^1] with { Length = runs[^1].Length + rune.Utf16SequenceLength };
            else runs.Add(new Run(i, rune.Utf16SequenceLength, cjk));
            i += rune.Utf16SequenceLength;
        }
        return runs;
    }
}
