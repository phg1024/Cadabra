using System.Drawing;

namespace Cadabra;

/// <summary>
/// Where the recording bar goes: just above the text being written into, as on the Mac (TextInjector.caretRect,
/// HUD.origin), found once when the recording starts; at the bottom of the screen when the app doesn't say.
/// </summary>
public static class BarPlacement
{
    /// <summary>What the bar is put next to, and where that came from (for the log).</summary>
    public readonly record struct Anchor(Rectangle Rect, string Source);

    /// <summary>A field taller than this (at 96 DPI) is a document, not an input box: the bar doesn't go above all of it.</summary>
    public const int TallestField = 240;

    /// <summary>Text taller than this (at 96 DPI) isn't a line at the caret.</summary>
    public const int TallestLine = 80;

    /// <summary>
    /// The text at the caret (the selection, or the character before the caret) as UI Automation gives it, else the
    /// system caret, else the focused field when it's input-box sized. Empty or off-screen rectangles don't count.
    /// </summary>
    public static Anchor? Pick(Rectangle? text, Rectangle? caret, Rectangle? field, float scale)
    {
        static bool Usable(Rectangle? r) => r is { Width: >= 0, Height: > 0 } v && !(v.X == 0 && v.Y == 0 && v.Width <= 2);
        // An empty text box gives its whole self as "the character at the caret".
        if (Usable(text) && text!.Value.Height <= TallestLine * scale) return new(text.Value, "text");
        if (Usable(caret)) return new(caret!.Value, "caret");
        if (Usable(field) && field!.Value.Height <= TallestField * scale) return new(field.Value, "field");
        return null;
    }

    /// <summary>
    /// The window's top-left for a bar bitmap of <paramref name="size"/>, which has <paramref name="room"/> pixels of
    /// shadow on each side: the bar itself just above <paramref name="anchor"/> and centered on it, below it when the
    /// screen ends first; without an anchor, at the bottom of <paramref name="area"/>, in the middle.
    /// </summary>
    public static Point Origin(Rectangle? anchor, Size size, Rectangle area, int room, float scale)
    {
        int gap = (int)(4 * scale);
        Point at;
        if (anchor is { } a && area.IntersectsWith(a))
        {
            at = new Point(a.Left + a.Width / 2 - size.Width / 2, a.Top - gap - size.Height + room);
            if (at.Y + room < area.Top) at.Y = a.Bottom + gap - room;
        }
        else
        {
            at = new Point(area.Left + (area.Width - size.Width) / 2, area.Bottom - size.Height - (int)(36 * scale) + room);
        }
        at.X = Math.Clamp(at.X, area.Left - room, Math.Max(area.Left - room, area.Right - size.Width + room));
        at.Y = Math.Clamp(at.Y, area.Top - room, Math.Max(area.Top - room, area.Bottom - size.Height + room));
        return at;
    }
}
