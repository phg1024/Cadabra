using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace Cadabra.App;

/// <summary>
/// Cadabra's colors and its mark, as in docs/visual-language.md, and whether Windows is in light or dark
/// mode. The windows (WPF, Fluent) and the recording bar (drawn here) both take their colors from it.
/// </summary>
internal static class Look
{
    // Brand
    public static readonly Color Sky = Color.FromArgb(0x47, 0xA3, 0xFB);
    public static readonly Color Indigo = Color.FromArgb(0x54, 0x6B, 0xFA);
    public static readonly Color Violet = Color.FromArgb(0x9E, 0x52, 0xF2);
    public static readonly Color Accent = Color.FromArgb(0x6A, 0x5C, 0xF5);
    public static readonly Color AccentDark = Color.FromArgb(0x9B, 0x8C, 0xFF);
    public static readonly Color Ink = Color.FromArgb(0x17, 0x14, 0x2B);
    // The stage: the mark's gradient made pale
    public static readonly Color StageSky = Color.FromArgb(0xD1, 0xE8, 0xFE);
    public static readonly Color StageIndigo = Color.FromArgb(0xD4, 0xDA, 0xFE);
    public static readonly Color StageViolet = Color.FromArgb(0xE7, 0xD4, 0xFC);
    public static readonly Color ClayPurple = Color.FromArgb(0x8B, 0x74, 0xE8);
    public static readonly Color Gold = Color.FromArgb(0xF7, 0xC5, 0x48);
    public static readonly Color GoldEdge = Color.FromArgb(0xE0, 0x9A, 0x1F);
    public static readonly Color NoticeLight = Color.FromArgb(0xE8, 0x59, 0x0C);
    public static readonly Color NoticeDark = Color.FromArgb(0xFF, 0xA9, 0x4D);

    /// <summary>For snapshots: light or dark regardless of the system.</summary>
    public static bool? Override;

    /// <summary>Windows' app mode (Settings › Personalization › Colors).</summary>
    public static bool Dark
    {
        get
        {
            if (Override is { } forced) return forced;
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
    }

    /// <summary><paramref name="count"/> colors evenly along the stops, so a waveform shades from the first to the last.</summary>
    public static Color[] Ramp(int count, params Color[] stops)
    {
        var colors = new Color[count];
        for (int i = 0; i < count; i++)
        {
            double t = (double)i / Math.Max(count - 1, 1) * (stops.Length - 1);
            int k = Math.Min((int)t, stops.Length - 2);
            double u = t - k;
            int Mix(int a, int b) => (int)Math.Round(a * (1 - u) + b * u);
            colors[i] = Color.FromArgb(Mix(stops[k].R, stops[k + 1].R), Mix(stops[k].G, stops[k + 1].G), Mix(stops[k].B, stops[k + 1].B));
        }
        return colors;
    }

    /// <summary>The first UI font Windows has: Segoe UI Variable on Windows 11, else Segoe UI.</summary>
    public static readonly string FontFamily = new[] { "Segoe UI Variable Text", "Segoe UI" }
        .FirstOrDefault(name => System.Drawing.FontFamily.Families.Any(f => f.Name == name)) ?? "Segoe UI";

    /// <summary>Microsoft YaHei UI for text with Chinese, Japanese or Korean in it; the UI font otherwise.</summary>
    public static string FamilyFor(string text) =>
        HasYaHei && text.Any(c => c >= 0x2E80 && c <= 0x9FFF || c >= 0xAC00 && c <= 0xD7AF || c >= 0xFF00 && c <= 0xFFEF) ? "Microsoft YaHei UI" : FontFamily;

    static readonly bool HasYaHei = System.Drawing.FontFamily.Families.Any(f => f.Name == "Microsoft YaHei UI");

    /// <summary>A plump five-pointed star: rounded corners from a round-joined stroke in the same gold.</summary>
    public static void Star(Graphics g, PointF center, float radius, int alpha = 255)
    {
        using var path = new GraphicsPath();
        var points = new PointF[10];
        for (int i = 0; i < 10; i++)
        {
            float r = i % 2 == 0 ? radius : radius * 0.5f;
            double angle = -Math.PI / 2 + i * Math.PI / 5;
            points[i] = new PointF(center.X + (float)Math.Cos(angle) * r, center.Y + (float)Math.Sin(angle) * r);
        }
        path.AddPolygon(points);
        using (var edge = new Pen(Color.FromArgb(alpha, GoldEdge), radius * 0.42f) { LineJoin = LineJoin.Round }) g.DrawPath(edge, path);
        using (var gold = new Pen(Color.FromArgb(alpha, Gold), radius * 0.28f) { LineJoin = LineJoin.Round }) g.DrawPath(gold, path);
        using var fill = new SolidBrush(Color.FromArgb(alpha, Gold));
        g.FillPath(fill, path);
    }

    /// <summary>The mark: six white bars and gold stars on the mark gradient, a rounded tile <paramref name="size"/> pixels wide.</summary>
    public static Bitmap Mark(int size)
    {
        var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        float s = size;
        using (var tile = Rounded(new RectangleF(0, 0, s, s), s * 0.28f))
        using (var gradient = new LinearGradientBrush(new PointF(0, 0), new PointF(s, s), Sky, Violet))
        {
            gradient.InterpolationColors = new ColorBlend { Colors = [Sky, Indigo, Violet], Positions = [0f, 0.5f, 1f] };
            g.FillPath(gradient, tile);
        }
        float[] heights = [0.158f, 0.414f, 0.66f, 0.344f, 0.521f, 0.221f];
        float[] xs = [0.240f, 0.349f, 0.450f, 0.549f, 0.655f, 0.759f];
        const float width = 0.06f;
        using (var white = new SolidBrush(Color.White))
        {
            for (int i = 0; i < 6; i++)
            {
                using var bar = Rounded(new RectangleF((xs[i] - width / 2) * s, (0.5f - heights[i] / 2) * s, width * s, heights[i] * s), width * s / 2);
                g.FillPath(white, bar);
            }
        }
        Star(g, new PointF(0.80f * s, 0.20f * s), 0.075f * s);
        Star(g, new PointF(0.21f * s, 0.80f * s), 0.045f * s);
        using var dot = new SolidBrush(Gold);
        g.FillEllipse(dot, (0.21f - 0.017f) * s, (0.22f - 0.017f) * s, 0.034f * s, 0.034f * s);
        g.FillEllipse(dot, (0.80f - 0.015f) * s, (0.80f - 0.015f) * s, 0.030f * s, 0.030f * s);
        return bitmap;
    }

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>A GDI+ bitmap for WPF.</summary>
    public static System.Windows.Media.Imaging.BitmapSource ToWpf(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            var source = System.Windows.Media.Imaging.BitmapSource.Create(bitmap.Width, bitmap.Height, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32, null, data.Scan0, data.Stride * bitmap.Height, data.Stride);
            source.Freeze();
            return source;
        }
        finally { bitmap.UnlockBits(data); }
    }
}
