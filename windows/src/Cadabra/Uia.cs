using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Cadabra.App;

/// <summary>
/// The focused text field of the app in front, through UI Automation: its text, where the caret is, and
/// whether it is a password field. Every call runs on a worker thread with a short time limit, since a hung
/// app would otherwise hold it up indefinitely. Apps that don't expose their text simply give nothing.
/// </summary>
internal static class Uia
{
    static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(400);

    public sealed record Field(AutomationElement Element, int[] RuntimeId, bool IsPassword);

    static T? Within<T>(Func<T?> read) where T : class
    {
        var task = Task.Run(() => { try { return read(); } catch (Exception) { return null; } });
        return task.Wait(Limit) ? task.Result : null;
    }

    /// <summary>The first query of a process loads the UI Automation client, which can take longer than <see cref="Limit"/>:
    /// done once ahead of time, without the limit.</summary>
    public static void WarmUp()
    {
        try { _ = AutomationElement.FocusedElement?.Current.ProcessId; } catch (Exception) { }
    }

    public static Field? Focused() => Within(() =>
    {
        var element = AutomationElement.FocusedElement;
        if (element == null) return null;
        if (element.Current.ProcessId == Environment.ProcessId) return null;
        return new Field(element, element.GetRuntimeId(), element.Current.IsPassword);
    });

    public static bool Same(Field a, Field b) => a.RuntimeId.SequenceEqual(b.RuntimeId);

    /// <summary>The field's whole text, and the caret as a UTF-16 offset into it (null when the app doesn't say).</summary>
    public static (string Text, int? Caret)? Read(Field field) => Within<Tuple<string, int?>>(() =>
    {
        var element = field.Element;
        if (element.TryGetCurrentPattern(TextPattern.Pattern, out var p) && p is TextPattern text)
        {
            var document = text.DocumentRange;
            var all = document.GetText(100_000);
            int? caret = null;
            var selection = text.GetSelection();
            if (selection.Length > 0)
            {
                var before = document.Clone();
                before.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection[0], TextPatternRangeEndpoint.Start);
                caret = before.GetText(100_000).Length;
            }
            return Tuple.Create(all, caret);
        }
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var v) && v is ValuePattern value)
            return Tuple.Create(value.Current.Value ?? "", (int?)null);
        return null;
    }) is { } t ? (t.Item1, t.Item2) : null;

    /// <summary>
    /// The text right before the caret (or the selection) in <paramref name="field"/>, at most about
    /// <paramref name="limit"/> characters of it, and whether something is selected instead of a plain caret.
    /// Null text when the app doesn't say where its caret is (no TextPattern, or it took too long).
    /// </summary>
    public static (string? Text, bool Selected) BeforeCaret(Field field, int limit) => Within<object>(() =>
    {
        if (!field.Element.TryGetCurrentPattern(TextPattern.Pattern, out var p) || p is not TextPattern text) return null;
        if (text.SupportedTextSelection == SupportedTextSelection.None) return null;
        var selection = text.GetSelection();
        if (selection.Length != 1) return selection.Length == 0 ? null : Tuple.Create<string?, bool>(null, true);
        var caret = selection[0];
        bool selected = caret.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End) != 0;
        var before = caret.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start);
        // A Character unit is a UTF-16 code unit in some apps and a whole character in others: either way this
        // reaches back at least `limit` code units' worth, which is all the core compares.
        before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -limit);
        return Tuple.Create<string?, bool>(before.GetText(limit * 2 + 16), selected);
    }) is Tuple<string?, bool> t ? (t.Item1, t.Item2) : (null, false);

    /// <summary>
    /// The selected text in <paramref name="field"/>: empty when nothing is selected, null when the app
    /// doesn't say (no TextPattern, or it took too long).
    /// </summary>
    public static string? Selected(Field field) => Within(() =>
    {
        if (!field.Element.TryGetCurrentPattern(TextPattern.Pattern, out var p) || p is not TextPattern text) return null;
        if (text.SupportedTextSelection == SupportedTextSelection.None) return null;
        var ranges = text.GetSelection();
        return string.Concat(ranges.Select(r => r.GetText(100_000)));
    });

    /// <summary>The text around the caret in the focused field, for the decoder and the corrector.</summary>
    public static FocusContext? Context()
    {
        var field = Focused();
        if (field == null || field.IsPassword) return null;
        if (Read(field) is not { } read || read.Text.Length == 0) return null;
        var context = FocusContext.Around(read.Text, read.Caret ?? read.Text.Length);
        return context.IsEmpty ? null : context;
    }

    /// <summary>
    /// What the recording bar goes next to (<see cref="BarPlacement.Pick"/>): the text at the caret, the system caret,
    /// or the focused field. Null when the app says none of them.
    /// </summary>
    public static BarPlacement.Anchor? BarAnchor(float scale)
    {
        System.Drawing.Rectangle? caret = null;
        var hwnd = Native.GetForegroundWindow();
        var info = new Native.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.GUITHREADINFO>() };
        uint thread = Native.GetWindowThreadProcessId(hwnd, out _);
        if (Native.GetGUIThreadInfo(thread, ref info) && info.hwndCaret != IntPtr.Zero)
        {
            var point = new System.Drawing.Point(info.rcCaret.Left, info.rcCaret.Top);
            Native.ClientToScreen(info.hwndCaret, ref point);
            int h = Math.Max(info.rcCaret.Bottom - info.rcCaret.Top, 16);
            caret = new System.Drawing.Rectangle(point, new System.Drawing.Size(2, h));
        }
        var found = Within<Tuple<System.Drawing.Rectangle?, System.Drawing.Rectangle?>>(() =>
        {
            var field = AutomationElement.FocusedElement;
            if (field == null || field.Current.ProcessId == Environment.ProcessId) return null;
            System.Drawing.Rectangle? text = null;
            if (field.TryGetCurrentPattern(TextPattern.Pattern, out var p) && p is TextPattern pattern)
                text = TextAtCaret(pattern);
            var b = field.Current.BoundingRectangle;
            System.Drawing.Rectangle? box = b.IsEmpty || double.IsInfinity(b.Width) ? null
                : new System.Drawing.Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height);
            return Tuple.Create(text, box);
        });
        return BarPlacement.Pick(found?.Item1, caret, found?.Item2, scale);
    }

    /// <summary>
    /// Where the selection is, or for a plain caret the character before it (a caret alone often has no
    /// rectangle), or after it at the very start.
    /// </summary>
    static System.Drawing.Rectangle? TextAtCaret(TextPattern pattern)
    {
        var selection = pattern.GetSelection();
        if (selection.Length == 0) return null;
        var rects = selection[0].GetBoundingRectangles();
        if (rects.Length == 0)
        {
            var before = selection[0].Clone();
            if (before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1) != 0)
                rects = before.GetBoundingRectangles();
        }
        if (rects.Length == 0)
        {
            var after = selection[0].Clone();
            after.ExpandToEnclosingUnit(TextUnit.Character);
            rects = after.GetBoundingRectangles();
        }
        if (rects.Length == 0 || rects[0].Height <= 0) return null;
        var r = rects[^1];   // the last line of a selection: where writing goes on
        return new System.Drawing.Rectangle((int)r.X, (int)r.Y, Math.Max(2, (int)r.Width), (int)r.Height);
    }
}
