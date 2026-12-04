using System.Runtime.InteropServices;

namespace Cadabra.App;

/// <summary>
/// Watches the keyboard for the dictation key (a modifier used on its own) and esc, through a low-level
/// keyboard hook on a thread of its own: Windows drops a hook that answers slowly, so it never waits on
/// the UI thread. Events are handed to the UI thread. Keys go on to the app in front as usual, except esc
/// when it cancels something.
/// </summary>
internal sealed class HotkeyMonitor : IDisposable
{
    /// <summary>Marks Cadabra's own synthetic key events, so the hook ignores them.</summary>
    public const nuint Marker = 0x4361_6462;   // "Cadb"

    public Hotkey Hotkey { get; set; }
    /// <summary>The rewrite key, or null.</summary>
    public Hotkey? EditHotkey { get; set; }
    public Action? OnDown, OnUp, OnChord, OnEditDown, OnEditUp;
    /// <summary>Returns whether esc cancelled something (and so goes no further).</summary>
    public Func<bool>? OnEscape;
    /// <summary>Settings is waiting for a key: gets every key down (virtual key); returns whether to swallow it.</summary>
    public Func<int, bool>? OnCapture;

    readonly SynchronizationContext ui;
    Thread? thread;
    uint threadId;
    IntPtr hook;
    Native.HookProc? proc;   // kept alive while the hook exists
    bool held, editHeld;
    readonly ManualResetEventSlim started = new();
    readonly AutoResetEvent defuse = new(false);
    bool stopping;

    public bool IsRunning => hook != IntPtr.Zero;

    public HotkeyMonitor(Hotkey hotkey, SynchronizationContext ui)
    {
        Hotkey = hotkey;
        this.ui = ui;
    }

    public bool Start()
    {
        if (thread != null) return IsRunning;
        thread = new Thread(Run) { IsBackground = true, Name = "Cadabra keyboard hook" };
        thread.Start();
        new Thread(() => { while (defuse.WaitOne() && !stopping) TextInjector.DefuseAlt(); })
            { IsBackground = true, Name = "Cadabra Alt", Priority = ThreadPriority.AboveNormal }.Start();
        started.Wait(TimeSpan.FromSeconds(5));
        return IsRunning;
    }

    void Run()
    {
        threadId = Native.GetCurrentThreadId();
        proc = Hook;
        hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, proc, Native.GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero) Cadabra.Log.Write($"keyboard hook failed: {Marshal.GetLastWin32Error()}");
        started.Set();
        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
        if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (thread == null) return;
        stopping = true;
        defuse.Set();
        Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        thread.Join(1000);
        thread = null;
    }

    IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if (info.dwExtraInfo != Marker && Handle((int)wParam, (int)info.vkCode)) return 1;
        }
        return Native.CallNextHookEx(hook, code, wParam, lParam);
    }

    /// <summary>Returns whether to swallow the key. Runs on the hook's thread; anything slow goes to the UI thread.</summary>
    internal bool Handle(int message, int vk)
    {
        bool down = message is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
        bool up = message is Native.WM_KEYUP or Native.WM_SYSKEYUP;
        if (OnCapture is { } capture && down) return Send(() => capture(vk));
        if (vk == Hotkey.VirtualKey()) return Track(vk, ref held, down, up, OnDown, OnUp);
        if (EditHotkey is { } edit && vk == edit.VirtualKey()) return Track(vk, ref editHeld, down, up, OnEditDown, OnEditUp);
        if (vk == 0x1B && down)   // esc
            return OnEscape is { } escape && Send(escape);
        if ((held || editHeld) && down) Post(OnChord);   // Alt+F-style: the key was a modifier for something else
        return false;
    }

    /// <summary>
    /// A press and a release of one of Cadabra's keys. The repeats Windows sends while it is held are
    /// swallowed: what Cadabra types meanwhile lets go of the modifier first (Alt+Backspace would undo,
    /// Ctrl+Backspace take a word), and a repeat would put it down again.
    /// </summary>
    bool Track(int vk, ref bool isHeld, bool down, bool up, Action? onDown, Action? onUp)
    {
        if (down && isHeld) return true;
        if (down)
        {
            isHeld = true;
            // Alt pressed and released on its own opens the app's menu, which then eats the next key (a
            // backspace of the live text, say). The harmless key that makes it a chord must come after this
            // press and before its release: sent from inside the hook it can overtake the press, and from the
            // UI thread it was late whenever that thread was busy, so a thread of its own sends it.
            if (vk is 0xA4 or 0xA5) defuse.Set();
            Post(onDown);
        }
        else if (up && isHeld) { isHeld = false; Post(onUp); }
        return false;
    }

    void Post(Action? action)
    {
        if (action != null) ui.Post(_ => action(), null);
    }

    /// <summary>Asks the UI thread and waits for the answer (briefly: the keyboard waits too).</summary>
    bool Send(Func<bool> question)
    {
        bool answer = false;
        var done = new ManualResetEventSlim();   // not disposed: the UI thread may still set it after a timeout
        ui.Post(_ => { try { answer = question(); } finally { done.Set(); } }, null);
        return done.Wait(200) && answer;
    }
}
