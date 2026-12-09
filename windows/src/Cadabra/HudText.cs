using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using W = System.Windows;
using WM = System.Windows.Media;
using WMI = System.Windows.Media.Imaging;

namespace Cadabra.App;

/// <summary>
/// The recording bar's text. Drawn by WPF, like the settings window, not GDI+, whose small text came out thin
/// and ragged; Chinese, Japanese and Korean in Microsoft YaHei UI and the rest in the UI font, run by run
/// (<see cref="FontRuns"/>); every line on the UI font's baseline, so it doesn't jump when Chinese comes in.
/// Sizes are in pixels.
/// </summary>
internal static class HudText
{
    static readonly WM.FontFamily Latin = new(Look.FontFamily + ", Segoe UI");
    static readonly WM.FontFamily Cjk = new("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");

    static WM.FormattedText Format(string s, float px, bool strong, Color color)
    {
        var typeface = new WM.Typeface(Latin, W.FontStyles.Normal, strong ? W.FontWeights.SemiBold : W.FontWeights.Normal, W.FontStretches.Normal);
        var brush = new WM.SolidColorBrush(WM.Color.FromArgb(color.A, color.R, color.G, color.B));
        brush.Freeze();
        var text = new WM.FormattedText(s, CultureInfo.CurrentUICulture, W.FlowDirection.LeftToRight, typeface, px, brush, 1.0);
        foreach (var run in FontRuns.Split(s))
            if (run.Cjk) text.SetFontFamily(Cjk, run.Start, run.Length);
        return text;
    }

    public static float Width(string s, float px, bool strong = false) =>
        s.Length == 0 ? 0 : (float)Format(s, px, strong, Color.Black).WidthIncludingTrailingWhitespace;

    /// <summary>Draws <paramref name="s"/> from <paramref name="left"/>, its line centered on <paramref name="mid"/>.</summary>
    public static void Draw(Graphics g, string s, float px, bool strong, Color color, float left, float mid)
    {
        if (s.Length == 0) return;
        var text = Format(s, px, strong, color);
        // The baseline where the UI font's line, centered on mid, has it, whatever fonts the text uses.
        double baseline = mid - Latin.LineSpacing * px / 2 + Latin.Baseline * px;
        double x = left, y = baseline - text.Baseline;
        int pad = (int)Math.Ceiling(px / 2), ix = (int)Math.Floor(x) - pad, iy = (int)Math.Floor(y) - pad;
        int w = (int)Math.Ceiling(text.WidthIncludingTrailingWhitespace) + 2 * pad + 1, h = (int)Math.Ceiling(text.Height) + 2 * pad + 1;

        var visual = new WM.DrawingVisual();
        WM.TextOptions.SetTextFormattingMode(visual, WM.TextFormattingMode.Ideal);
        WM.TextOptions.SetTextRenderingMode(visual, WM.TextRenderingMode.Grayscale);
        using (var dc = visual.RenderOpen()) dc.DrawText(text, new W.Point(x - ix, y - iy));
        var target = new WMI.RenderTargetBitmap(w, h, 96, 96, WM.PixelFormats.Pbgra32);
        target.Render(visual);
        var pixels = new byte[w * h * 4];
        target.CopyPixels(pixels, w * 4, 0);

        // Premultiplied BGRA either way: copied as is, and put down pixel for pixel.
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        for (int row = 0; row < h; row++) Marshal.Copy(pixels, row * w * 4, data.Scan0 + row * data.Stride, w * 4);
        bitmap.UnlockBits(data);
        var state = g.Save();
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        g.DrawImage(bitmap, new Rectangle(ix, iy, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
        g.Restore(state);
    }
}
