using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Cadabra.App;

/// <summary>
/// The small bar that shows Cadabra is listening (with the microphone's level), working, or done. It
/// never takes focus and lets clicks through, so typing and clicking go on in the app underneath.
/// </summary>
internal sealed class Hud : Form
{
    public enum Mode { Hidden, Recording, Transcribing, Message }

    Mode mode = Mode.Hidden;
    string message = "";
    Color accent = Color.FromArgb(124, 92, 255);
    readonly float[] levels = new float[28];
    DateTime started;
    readonly System.Windows.Forms.Timer tick = new() { Interval = 50 };
    readonly System.Windows.Forms.Timer hideTimer = new();
    int spinner;

    /// <summary>The hint under the level bars, e.g. "press right Alt again to finish".</summary>
    public string Hint { get; set; } = "";

    public Hud()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.FromArgb(30, 30, 36);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10f);
        DoubleBuffered = true;
        Size = new Size(340, 52);
        tick.Tick += (_, _) => { spinner++; Invalidate(); };
        hideTimer.Tick += (_, _) => { hideTimer.Stop(); HideBar(); };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Windows 11 rounds the corners itself; elsewhere the region below does.
        int round = 2;
        if (DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int)) != 0) ApplyRegion();
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    void ApplyRegion()
    {
        using var path = Rounded(new Rectangle(0, 0, Width, Height), Height / 2);
        Region = new Region(path);
    }

    static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Level(float level)
    {
        Array.Copy(levels, 1, levels, 0, levels.Length - 1);
        levels[^1] = level;
        if (mode == Mode.Recording) Invalidate();
    }

    public void ShowRecording()
    {
        Array.Clear(levels);
        started = DateTime.UtcNow;
        Present(Mode.Recording, "");
    }

    public void ShowTranscribing() => Present(Mode.Transcribing, S.T("识别中", "Transcribing"));

    /// <summary>A message that goes away by itself.</summary>
    public void Flash(string text, double seconds = 1.8)
    {
        Present(Mode.Message, text);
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
        mode = newMode;
        message = text;
        using (var g = CreateGraphics())
        {
            int width = newMode == Mode.Message
                ? (int)Math.Clamp(g.MeasureString(Shorten(text), Font).Width + 56, 180, 560)
                : 340;
            Size = new Size(width, 52);
        }
        if (Environment.OSVersion.Version.Build < 22000) ApplyRegion();
        Place();
        tick.Start();
        if (!Visible) Show();
        Invalidate();
    }

    /// <summary>Under the caret when the app says where it is; otherwise at the bottom of the screen in use.</summary>
    void Place()
    {
        var caret = Uia.CaretRect();
        var screen = caret is { } c ? Screen.FromPoint(c.Location) : Screen.FromHandle(Native.GetForegroundWindow());
        var area = screen.WorkingArea;
        Point at;
        if (caret is { } r && area.Contains(r.Location))
        {
            at = new Point(r.Left - Width / 2, r.Bottom + 12);
            if (at.Y + Height > area.Bottom) at.Y = r.Top - Height - 12;
        }
        else
        {
            at = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - 72);
        }
        at.X = Math.Clamp(at.X, area.Left + 8, area.Right - Width - 8);
        at.Y = Math.Clamp(at.Y, area.Top + 8, area.Bottom - Height - 8);
        Location = at;
    }

    static string Shorten(string text) => text.Length > 60 ? "…" + text[^59..] : text;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(BackColor);
        int mid = Height / 2;
        using var white = new SolidBrush(Color.White);
        using var dim = new SolidBrush(Color.FromArgb(170, 255, 255, 255));
        switch (mode)
        {
            case Mode.Recording:
            {
                bool on = (spinner / 10) % 2 == 0;
                using (var red = new SolidBrush(on ? Color.FromArgb(255, 69, 58) : Color.FromArgb(150, 255, 69, 58)))
                    g.FillEllipse(red, 18, mid - 6, 12, 12);
                using var bar = new SolidBrush(accent);
                for (int i = 0; i < levels.Length; i++)
                {
                    float h = 4 + levels[i] * 26;
                    g.FillRectangle(bar, 42 + i * 6, mid - h / 2, 3, h);
                }
                var elapsed = DateTime.UtcNow - started;
                var time = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
                g.DrawString(time, Font, white, Width - 18 - g.MeasureString(time, Font).Width, mid - 10);
                if (Hint.Length > 0)
                {
                    using var small = new Font(Font.FontFamily, 7.5f);
                    var size = g.MeasureString(Hint, small);
                    g.DrawString(Hint, small, dim, 42 + (levels.Length * 6 - size.Width) / 2, Height - size.Height - 1);
                }
                break;
            }
            case Mode.Transcribing:
            {
                for (int i = 0; i < 3; i++)
                {
                    int alpha = (spinner / 4 + i) % 3 == 0 ? 255 : 110;
                    using var dot = new SolidBrush(Color.FromArgb(alpha, accent));
                    g.FillEllipse(dot, 20 + i * 12, mid - 4, 8, 8);
                }
                g.DrawString(message, Font, white, 64, mid - 10);
                break;
            }
            case Mode.Message:
            {
                using var dot = new SolidBrush(accent);
                g.FillEllipse(dot, 18, mid - 5, 10, 10);
                g.DrawString(Shorten(message), Font, white, 38, mid - 10);
                break;
            }
        }
    }
}
