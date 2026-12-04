using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Cadabra.App;

/// <summary>
/// The small bar that shows Cadabra is listening (with the microphone's level and the words so far),
/// working, or done: the Mac's recording bar, in the same colors (docs/visual-language.md). A layered
/// window with per-pixel alpha, so its rounded ends and soft shadow are smooth. It never takes focus and
/// lets clicks through, so typing and clicking go on in the app underneath.
/// </summary>
internal sealed class Hud : Form
{
    public enum Mode { Hidden, Recording, Transcribing, Done, Message }

    /// <summary>Everything the bar shows at one moment; <see cref="Render"/> draws it.</summary>
    internal sealed record State(Mode Mode, string Text = "", float[]? Levels = null, TimeSpan Elapsed = default,
                                 string Hint = "", string Live = "", int Tick = 0, bool Pasted = true);

    Mode mode = Mode.Hidden;
    string message = "";
    bool pasted;
    readonly float[] levels = new float[LevelCount];
    DateTime started;
    readonly System.Windows.Forms.Timer tick = new() { Interval = 50 };
    readonly System.Windows.Forms.Timer hideTimer = new();
    int ticks;
    byte opacity;
    string live = "";
    Size lastSize;

    const int LevelCount = 28;

    /// <summary>The hint after the time, e.g. "release to finish".</summary>
    public string Hint { get; set; } = "";

    /// <summary>The words recognized so far, shown while recording (the end of them, if long).</summary>
    public string LiveText
    {
        get => live;
        set { if (live != value) { live = value; if (mode == Mode.Recording) Redraw(place: true); } }
    }

    public Hud()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        tick.Tick += (_, _) =>
        {
            ticks++;
            if (opacity < 255) opacity = (byte)Math.Min(255, opacity + 64);   // a quick fade in
            Redraw(place: false);
        };
        hideTimer.Tick += (_, _) => { hideTimer.Stop(); HideBar(); };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_TRANSPARENT | WS_EX_LAYERED;
            return cp;
        }
    }

    public void Level(float level)
    {
        Array.Copy(levels, 1, levels, 0, levels.Length - 1);
        levels[^1] = level;
    }

    public void ShowRecording()
    {
        Array.Clear(levels);
        started = DateTime.UtcNow;
        live = "";
        Present(Mode.Recording, "");
    }

    public void ShowTranscribing() => Present(Mode.Transcribing, S.T("识别中…", "Transcribing…"));

    /// <summary>Working on something that takes a while, e.g. "Rewriting: make it formal".</summary>
    public void ShowWorking(string text) => Present(Mode.Transcribing, text);

    /// <summary>The text went in (or, <paramref name="wasPasted"/> false, is on the clipboard). Goes away by itself.</summary>
    public void Done(bool wasPasted)
    {
        pasted = wasPasted;
        Present(Mode.Done, "");
        AutoHide(wasPasted ? 1.2 : 2.2);
    }

    /// <summary>A notice ("Cancelled", "Didn't hear anything") that goes away by itself.</summary>
    public void Flash(string text, double seconds = 1.8)
    {
        Present(Mode.Message, text);
        AutoHide(seconds);
    }

    void AutoHide(double seconds)
    {
        hideTimer.Interval = (int)(seconds * 1000);
        hideTimer.Start();
    }

    public void HideBar()
    {
        mode = Mode.Hidden;
        tick.Stop();
        hideTimer.Stop();
        Hide();
    }

    void Present(Mode newMode, string text)
    {
        hideTimer.Stop();
        bool wasHidden = mode == Mode.Hidden || !Visible;
        mode = newMode;
        message = text;
        if (wasHidden) opacity = 0;
        if (!Visible) Show();
        tick.Start();
        Redraw(place: true);
    }

    State Current => new(mode, message, levels, DateTime.UtcNow - started, Hint, live, ticks, pasted);

    float UiScale => DeviceDpi / 96f;

    void Redraw(bool place)
    {
        if (mode == Mode.Hidden || !IsHandleCreated) return;
        using var bitmap = Render(Current, Look.Dark, UiScale);
        if (place || bitmap.Size != lastSize) Place(bitmap.Size);
        lastSize = bitmap.Size;
        Push(bitmap, opacity);
    }

    /// <summary>Under the caret when the app says where it is; otherwise at the bottom of the screen in use.</summary>
    void Place(Size size)
    {
        var caret = Uia.CaretRect();
        var screen = caret is { } c ? Screen.FromPoint(c.Location) : Screen.FromHandle(Native.GetForegroundWindow());
        var area = screen.WorkingArea;
        int margin = (int)(Room * UiScale);
        Point at;
        if (caret is { } r && area.Contains(r.Location))
        {
            at = new Point(r.Left - size.Width / 2, r.Bottom + (int)(4 * UiScale));
            if (at.Y + size.Height > area.Bottom) at.Y = r.Top - size.Height - (int)(4 * UiScale);
        }
        else
        {
            at = new Point(area.Left + (area.Width - size.Width) / 2, area.Bottom - size.Height - (int)(36 * UiScale) + margin);
        }
        at.X = Math.Clamp(at.X, area.Left - margin, Math.Max(area.Left - margin, area.Right - size.Width + margin));
        at.Y = Math.Clamp(at.Y, area.Top - margin, Math.Max(area.Top - margin, area.Bottom - size.Height + margin));
        Bounds = new Rectangle(at, size);
    }

    // MARK: Drawing

    /// <summary>Room around the bar for its shadow; the bar's height and its inner padding (at 96 DPI).</summary>
    const float Room = 12, BarHeight = 46, Inset = 18;

    /// <summary>The bar for <paramref name="state"/>, with its shadow, at <paramref name="scale"/> (DPI / 96).</summary>
    public static Bitmap Render(State state, bool dark, float scale)
    {
        var text = dark ? Color.White : Look.Ink;
        var notice = dark ? Look.NoticeDark : Look.NoticeLight;
        // Chinese, Japanese and Korean in a font made for them: GDI+'s fallback mixed glyphs of two fonts.
        string family = Look.FamilyFor(state.Mode == Mode.Recording ? state.Live + state.Hint : state.Text + S.T("已输入", "Done"));
        using var font = new Font(family, 13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var strong = new Font(family, 13 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font(family, 12 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var measure = Graphics.FromHwnd(IntPtr.Zero);
        float Width(string s, Font f) => s.Length == 0 ? 0 : measure.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic).Width;

        // The content, left to right, and how wide it is.
        float gap = 12 * scale, content;
        string time = "", shown;
        float timeWidth = 0;
        switch (state.Mode)
        {
            case Mode.Recording:
                time = $"{(int)state.Elapsed.TotalMinutes}:{state.Elapsed.Seconds:00}";
                timeWidth = Math.Max(34 * scale, Width(time, font));
                shown = state.Live.Length > 0 ? Tail(state.Live, 330 * scale, s => Width(s, font)) : state.Hint;
                content = 14 * scale + gap + 120 * scale + gap + timeWidth + (shown.Length > 0 ? gap + Width(shown, state.Live.Length > 0 ? font : small) : 0);
                break;
            case Mode.Done:
                shown = state.Pasted ? S.T("已输入", "Done") : S.T("已复制，Ctrl+V 粘贴", "Copied. Press Ctrl+V to paste");
                content = 26 * scale + Width(shown, strong);
                break;
            default:
                shown = Tail(state.Text, 420 * scale, s => Width(s, strong));
                content = 28 * scale + Width(shown, strong);
                break;
        }
        float barWidth = Math.Max(120 * scale, content + 2 * Inset * scale), barHeight = BarHeight * scale, room = Room * scale;
        var bitmap = new Bitmap((int)Math.Ceiling(barWidth + 2 * room), (int)Math.Ceiling(barHeight + 2 * room), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        var bar = new RectangleF(room, room - 2 * scale, barWidth, barHeight);
        // A soft shadow: many faint rings, darkest under the bar.
        for (int i = 10; i >= 0; i--)
        {
            var ring = bar;
            ring.Inflate((i * 0.9f - 2) * scale, (i * 0.9f - 2) * scale);
            ring.Offset(0, 3.5f * scale);
            using var path = Look.Rounded(ring, ring.Height / 2);
            using var shade = new SolidBrush(Color.FromArgb((int)((dark ? 13 : 6) * (1 - i / 11f) + 1), 0, 0, 0));
            g.FillPath(shade, path);
        }
        using (var capsule = Look.Rounded(bar, bar.Height / 2))
        {
            if (dark)
            {
                using var fill = new SolidBrush(Color.FromArgb(235, Look.Ink));
                g.FillPath(fill, capsule);
            }
            else
            {
                using var fill = new LinearGradientBrush(new PointF(bar.Left, bar.Top), new PointF(bar.Right, bar.Bottom), Look.StageSky, Look.StageViolet);
                fill.InterpolationColors = new ColorBlend { Colors = [Look.StageSky, Look.StageIndigo, Look.StageViolet], Positions = [0f, 0.5f, 1f] };
                g.FillPath(fill, capsule);
            }
            using var border = new Pen(Color.FromArgb(36, text), 1 * scale);
            g.DrawPath(border, capsule);
        }

        float x = bar.Left + Inset * scale, mid = bar.Top + bar.Height / 2;
        using var ink = new SolidBrush(text);
        void Draw(string s, Font f, Brush b, float left) =>
            g.DrawString(s, f, b, left, mid - f.GetHeight(g) / 2, StringFormat.GenericTypographic);

        switch (state.Mode)
        {
            case Mode.Recording:
            {
                // The gold star, pulsing.
                double pulse = 0.5 + 0.5 * Math.Cos(state.Tick * 0.05 * Math.PI * 2 / 1.2);
                Look.Star(g, new PointF(x + 7 * scale, mid), 7 * scale, (int)(150 + 105 * pulse));
                x += 14 * scale + gap;
                // The wave: one bar per level, shading Sky → Indigo → Violet (dark) or Clay purple (light).
                var colors = dark ? Look.Ramp(LevelCount, Look.Sky, Look.Indigo, Look.Violet) : Enumerable.Repeat(Look.ClayPurple, LevelCount).ToArray();
                var values = state.Levels ?? new float[LevelCount];
                float step = 120 * scale / LevelCount, w = Math.Max(2 * scale, step * 0.55f);
                for (int i = 0; i < LevelCount; i++)
                {
                    float h = Math.Max(3 * scale, Math.Min(1, values[i]) * 24 * scale);
                    using var path = Look.Rounded(new RectangleF(x + i * step + (step - w) / 2, mid - h / 2, w, h), w / 2);
                    using var brush = new SolidBrush(colors[i]);
                    g.FillPath(brush, path);
                }
                x += 120 * scale + gap;
                Draw(time, font, ink, x);
                x += timeWidth;
                if (shown.Length > 0)
                {
                    x += gap;
                    if (state.Live.Length > 0) Draw(shown, font, ink, x);
                    else
                    {
                        using var dim = new SolidBrush(Color.FromArgb(150, text));
                        Draw(shown, small, dim, x);
                    }
                }
                break;
            }
            case Mode.Transcribing:
            {
                // A turning arc.
                var box = new RectangleF(x + 1 * scale, mid - 8 * scale, 16 * scale, 16 * scale);
                using (var track = new Pen(Color.FromArgb(50, text), 2 * scale)) g.DrawEllipse(track, box);
                using (var arc = new Pen(text, 2 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(arc, box, state.Tick * 30 % 360, 100);
                Draw(shown, strong, ink, x + 28 * scale);
                break;
            }
            case Mode.Done:
            {
                var circle = new RectangleF(x, mid - 9 * scale, 18 * scale, 18 * scale);
                using (var fill = new SolidBrush(state.Pasted ? Color.FromArgb(0x34, 0xC7, 0x59) : Look.Gold)) g.FillEllipse(fill, circle);
                using (var white = new Pen(Color.White, 2 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    if (state.Pasted)
                        g.DrawLines(white, [new PointF(x + 5 * scale, mid), new PointF(x + 8 * scale, mid + 3 * scale), new PointF(x + 13.5f * scale, mid - 3.5f * scale)]);
                    else
                        g.DrawRectangle(white, x + 6 * scale, mid - 4.5f * scale, 6 * scale, 9 * scale);
                }
                Draw(shown, strong, ink, x + 26 * scale);
                break;
            }
            case Mode.Message:
            {
                var circle = new RectangleF(x, mid - 9 * scale, 18 * scale, 18 * scale);
                using (var fill = new SolidBrush(notice)) g.FillEllipse(fill, circle);
                using (var white = new Pen(Color.White, 2 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(white, x + 9 * scale, mid - 4.5f * scale, x + 9 * scale, mid + 1 * scale);
                    g.DrawLine(white, x + 9 * scale, mid + 4.4f * scale, x + 9 * scale, mid + 4.6f * scale);
                }
                using var orange = new SolidBrush(notice);
                Draw(shown, strong, orange, x + 28 * scale);
                break;
            }
        }
        return bitmap;
    }

    /// <summary>The end of <paramref name="text"/> that fits in <paramref name="room"/>, with "…" in front when cut.</summary>
    static string Tail(string text, float room, Func<string, float> width)
    {
        if (width(text) <= room) return text;
        var chars = Cadabra.Text.Chars(text);
        int lo = 1, hi = chars.Count;
        while (lo < hi)
        {
            int n = (lo + hi + 1) / 2;
            if (width("…" + string.Concat(chars.Skip(chars.Count - n))) <= room) lo = n; else hi = n - 1;
        }
        return "…" + string.Concat(chars.Skip(chars.Count - lo));
    }

    // MARK: Layered window

    const int WS_EX_LAYERED = 0x80000;

    [StructLayout(LayoutKind.Sequential)]
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int Cx, Cy; }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT position, ref SIZE size, IntPtr src, ref POINT source, int key, ref BLENDFUNCTION blend, int flags);

    /// <summary>Puts <paramref name="bitmap"/> on screen as the window's picture, alpha and all.</summary>
    void Push(Bitmap bitmap, byte alpha)
    {
        IntPtr screen = GetDC(IntPtr.Zero), memory = CreateCompatibleDC(screen), hbitmap = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hbitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(memory, hbitmap);
            var size = new SIZE { Cx = bitmap.Width, Cy = bitmap.Height };
            var position = new POINT { X = Left, Y = Top };
            var origin = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screen, ref position, ref size, memory, ref origin, 0, ref blend, 2);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
            if (hbitmap != IntPtr.Zero) { SelectObject(memory, old); DeleteObject(hbitmap); }
            DeleteDC(memory);
        }
    }
}
