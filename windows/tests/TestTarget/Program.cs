// TestTarget <output file> [initial text]
// Shows a text box with the caret at the end, keeps itself in front, and writes the box's text to the file
// whenever it changes.
using System.Runtime.InteropServices;

ApplicationConfiguration.Initialize();
var output = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "testtarget.txt");
if (args.Contains("--web"))
{
    // WebView2 needs a single-threaded apartment, which top-level statements don't give the main thread.
    var thread = new Thread(() => Web(output));
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    return;
}
var form = new Form { Text = "Cadabra test target", Width = 900, Height = 420, StartPosition = FormStartPosition.CenterScreen, TopMost = true };
var box = new TextBox { Multiline = true, Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei UI", 14f), Text = args.Length > 1 ? args[1] : "" };
form.Controls.Add(box);
// A multiline TextBox has no Ctrl+A of its own.
box.KeyDown += (_, e) => { if (e.Control && e.KeyCode == Keys.A) { box.SelectAll(); e.SuppressKeyPress = true; } };
box.TextChanged += (_, _) => Save(output, box.Text);
form.Shown += (_, _) =>
{
    Save(output, box.Text);
    Front(form);
    box.Focus();
    box.SelectionStart = box.TextLength;
};
// The test may start other windows; take the focus back until the first text arrives.
var keep = new System.Windows.Forms.Timer { Interval = 500 };
keep.Tick += (_, _) =>
{
    var front = GetForegroundWindow();
    if (front == form.Handle) return;
    var title = new System.Text.StringBuilder(256);
    GetWindowText(front, title, 256);
    File.AppendAllText(output + ".front.log", $"{DateTime.Now:HH:mm:ss.fff} took the focus back from '{title}'\n");
    Front(form); box.Focus(); box.SelectionStart = box.TextLength;
};
keep.Start();
Application.Run(form);

// The test reads the file while this writes it. A write that met a read once threw here: WinForms' error dialog
// (titled like this window) took the focus, and the rest of a live edit went to it, leaving half a draft in the box.
// Written aside and moved over the file, so a read never finds it half written; tried again if a read has it open.
static void Save(string path, string text)
{
    var aside = path + ".writing";
    for (int i = 0; i < 50; i++)
    {
        try
        {
            File.WriteAllText(aside, text);
            File.Move(aside, path, overwrite: true);
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(10); }
    }
}

// TestTarget <output file> --web: the same in a web page (WebView2, so Chromium, as in browsers and Electron apps),
// a textarea near the bottom of the window as in chat apps.
static void Web(string output)
{
    var form = new Form { Text = "Cadabra web target", Width = 900, Height = 420, StartPosition = FormStartPosition.CenterScreen, TopMost = true };
    var web = new Microsoft.Web.WebView2.WinForms.WebView2 { Dock = DockStyle.Fill };
    form.Controls.Add(web);
    const string page = """
        <!doctype html><meta charset="utf-8">
        <body style="margin:0;height:100vh;display:flex;flex-direction:column;justify-content:flex-end;font:18px sans-serif">
        <textarea id="t" rows="2" style="margin:24px;font:inherit" aria-label="Message"></textarea>
        <script>
          const t = document.getElementById('t');
          t.focus();
          t.addEventListener('input', () => chrome.webview.postMessage(t.value));
        </script>
        """;
    void FocusText() { web.Focus(); _ = web.CoreWebView2?.ExecuteScriptAsync("document.getElementById('t').focus()"); }
    form.Shown += async (_, _) =>
    {
        Save(output, "");
        await web.EnsureCoreWebView2Async();
        web.CoreWebView2.WebMessageReceived += (_, e) => Save(output, e.TryGetWebMessageAsString());
        web.CoreWebView2.NavigationCompleted += (_, _) =>
        {
            Front(form); FocusText();
            File.WriteAllText(output + ".ready", "");
        };
        web.NavigateToString(page);
    };
    var keep = new System.Windows.Forms.Timer { Interval = 500 };
    keep.Tick += (_, _) => { if (GetForegroundWindow() != form.Handle) { Front(form); FocusText(); } };
    keep.Start();
    Application.Run(form);
}

static void Front(Form form)
{
    // Windows only lets the app in front give the focus away; pressing Alt makes it allow this one.
    keybd_event(0x12, 0, 0, 0);
    keybd_event(0x12, 0, 2, 0);
    SetForegroundWindow(form.Handle);
    form.Activate();
}

[DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int count);
[DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
