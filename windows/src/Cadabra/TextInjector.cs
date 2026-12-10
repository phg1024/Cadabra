namespace Cadabra.App;

/// <summary>
/// Puts text at the cursor of whatever app has focus: the clipboard and a synthetic Ctrl+V, then
/// (optionally) the previous clipboard back. Runs on the UI thread (the clipboard needs an STA thread).
/// </summary>
internal static class TextInjector
{
    /// <summary>Where the text should go: the window that had focus when the user finished speaking.</summary>
    public sealed record Target(IntPtr Window, Uia.Field? Field, bool Terminal = false)
    {
        /// <summary>Null when Cadabra's own window is in front (Settings), where there is nothing to compare.</summary>
        public static Target? Current()
        {
            var hwnd = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == Environment.ProcessId) return null;
            return new Target(hwnd, Uia.Focused(), Cadabra.Text.IsTerminal(ProgramName(pid)));
        }

        static string ProgramName(uint pid)
        {
            try { return System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
            catch (Exception) { return ""; }
        }

        /// <summary>Still in front, and (when the app tells) the same field.</summary>
        public bool IsStillFocused
        {
            get
            {
                if (Native.GetForegroundWindow() != Window) return false;
                if (Field == null || Uia.Focused() is not { } now) return true;
                return Uia.Same(Field, now);
            }
        }
    }

    /// <summary>Why a paste was not made; the text is on the clipboard instead.</summary>
    public enum Refusal { FocusMoved, SecureField }

    /// <summary>Pastes unless focus moved away from <paramref name="target"/> meanwhile or a password field has it.</summary>
    public static Refusal? Paste(string text, bool restoreClipboard, Target? target)
    {
        if (target != null && !target.IsStillFocused) return Refusal.FocusMoved;
        if (Uia.Focused() is { IsPassword: true }) return Refusal.SecureField;
        ClipboardSwap.Put(text, restoreClipboard ? TimeSpan.FromSeconds(3) : null);
        SendCtrlV();
        return null;
    }

    public static void Copy(string text) => ClipboardSwap.Put(text, null);

    /// <summary>Whether <paramref name="text"/> is now in the focused field: null when the app doesn't expose its text.</summary>
    public static bool? Landed(string text)
    {
        if (Uia.Focused() is not { } field || Uia.Read(field) is not { } read) return null;
        return read.Text.Contains(text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The selected text in the app in front: through UI Automation, or where the app doesn't say, by copying
    /// it (Ctrl+C) and putting the clipboard back. Empty when nothing is selected. Not in consoles, where
    /// Ctrl+C with nothing selected stops the program running there.
    /// </summary>
    public static async Task<string> Selection()
    {
        var field = Uia.Focused();
        if (field is { IsPassword: true }) return "";
        if (field != null && Uia.Selected(field) is { } selected) return selected;
        if (IsConsole(Native.GetForegroundWindow())) return "";
        return await ClipboardSwap.CopySelection() ?? "";
    }

    static bool IsConsole(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(128);
        Native.GetClassName(hwnd, name, name.Capacity);
        return name.ToString() is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS" or "mintty" or "VirtualConsoleClass";
    }

    internal static void SendCtrlV() => SendCtrl(0x56);

    internal static void SendCtrlC() => SendCtrl(0x43);

    static void SendCtrl(ushort key)
    {
        ReleaseModifiers();
        var inputs = new[]
        {
            Native.Key(0xA2, false, HotkeyMonitor.Marker),   // left Ctrl
            Native.Key(key, false, HotkeyMonitor.Marker),
            Native.Key(key, true, HotkeyMonitor.Marker),
            Native.Key(0xA2, true, HotkeyMonitor.Marker),
        };
        Native.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
    }

    /// <summary>
    /// Types <paramref name="text"/> as Unicode characters, in the same input stream as the backspaces before
    /// it: unlike a paste, it doesn't depend on when the app gets round to reading the clipboard. Line breaks
    /// are Enter.
    /// </summary>
    internal static void TypeText(string text)
    {
        if (text.Length == 0) return;
        ReleaseModifiers();
        var inputs = new List<Native.INPUT>(text.Length * 2);
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            if (c == '\n')
            {
                inputs.Add(Native.Key(0x0D, false, HotkeyMonitor.Marker));
                inputs.Add(Native.Key(0x0D, true, HotkeyMonitor.Marker));
                continue;
            }
            inputs.Add(Native.Unit(c, false, HotkeyMonitor.Marker));
            inputs.Add(Native.Unit(c, true, HotkeyMonitor.Marker));
        }
        Native.SendInput((uint)inputs.Count, [.. inputs], System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
    }

    /// <summary>Backspace <paramref name="count"/> times (with no modifier down: Ctrl+Backspace takes a word, Alt+Backspace undoes).</summary>
    internal static void SendBackspaces(int count)
    {
        if (count <= 0) return;
        ReleaseModifiers();
        var inputs = new Native.INPUT[count * 2];
        for (int i = 0; i < count; i++)
        {
            inputs[2 * i] = Native.Key(0x08, false, HotkeyMonitor.Marker);
            inputs[2 * i + 1] = Native.Key(0x08, true, HotkeyMonitor.Marker);
        }
        Native.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
    }

    /// <summary>
    /// Lets go of Alt, Ctrl, Shift and Win if Windows still thinks they are down (a toggle-mode recording ends
    /// with the key pressed again): Ctrl+V with Alt down would be something else.
    /// </summary>
    internal static void ReleaseModifiers()
    {
        var up = new List<Native.INPUT>();
        foreach (int vk in new[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
            if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0)
                up.Add(Native.Key((ushort)vk, true, HotkeyMonitor.Marker, extended: vk is 0xA3 or 0xA5 or 0x5B or 0x5C));
        if (up.Count == 0) return;
        // Alt or Win let go of with nothing pressed since would open the menu or Start: a harmless key first.
        if (up.Any(i => i.u.ki.wVk is 0xA4 or 0xA5 or 0x5B or 0x5C)) up.InsertRange(0, MenuMask());
        Native.SendInput((uint)up.Count, [.. up], System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
    }

    /// <summary>
    /// A harmless key press (VK 0xE8 is unassigned; AutoHotkey's "menu mask key" is the same): between an Alt
    /// press and its release it makes the two a chord, so the app in front doesn't open its menu.
    /// </summary>
    static Native.INPUT[] MenuMask() => [Native.Key(0xE8, false, HotkeyMonitor.Marker), Native.Key(0xE8, true, HotkeyMonitor.Marker)];

    /// <summary>The release of Alt key <paramref name="vk"/>, after the menu mask key, in one go.</summary>
    public static void ReleaseAlt(int vk)
    {
        Native.INPUT[] inputs = [.. MenuMask(), Native.Key((ushort)vk, true, HotkeyMonitor.Marker, extended: vk == 0xA5)];
        Native.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
    }
}

/// <summary>
/// Puts text on the clipboard for a paste and, a little later, puts back what the user had there (every
/// format that can be read back). Only the latest swap restores: a dictation pasted meanwhile keeps its own.
/// </summary>
internal static class ClipboardSwap
{
    static DataObject? saved;
    static int generation;
    static System.Windows.Forms.Timer? timer;

    public static void Put(string text, TimeSpan? restoreAfter)
    {
        timer?.Stop();
        if (restoreAfter != null && saved == null) saved = Snapshot();
        if (restoreAfter == null) saved = null;
        Retry(() => Clipboard.SetDataObject(restoreAfter == null ? new DataObject(DataFormats.UnicodeText, text) : Transient(text), true));
        int mine = ++generation;
        if (restoreAfter is { } delay)
        {
            timer = new System.Windows.Forms.Timer { Interval = (int)delay.TotalMilliseconds };
            timer.Tick += (_, _) => { timer?.Stop(); if (mine == generation) Settle(true); };
            timer.Start();
        }
    }

    /// <summary>
    /// Text that is on the clipboard only for a paste (the user's clipboard comes back after it): kept out of
    /// clipboard history (Win+V), the cloud clipboard and clipboard managers, so dictations don't pile up there.
    /// </summary>
    static DataObject Transient(string text)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, false, text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", false, new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory", false, new MemoryStream(new byte[4]));   // DWORD 0
        data.SetData("CanUploadToCloudClipboard", false, new MemoryStream(new byte[4]));
        return data;
    }

    /// <summary>
    /// Copies the selection in the app in front with Ctrl+C and puts the clipboard back. Null when nothing
    /// was copied (no selection, or an app that doesn't copy).
    /// </summary>
    public static async Task<string?> CopySelection()
    {
        timer?.Stop();
        var pending = saved;   // the user's clipboard, still due back from the last paste
        var keep = pending ?? Snapshot();
        saved = null;
        generation++;
        uint before = Native.GetClipboardSequenceNumber();
        TextInjector.SendCtrlC();
        for (int i = 0; i < 15 && Native.GetClipboardSequenceNumber() == before; i++) await Task.Delay(20);
        if (Native.GetClipboardSequenceNumber() == before)
        {
            saved = pending;
            Settle(true);
            return null;
        }
        await Task.Delay(30);   // some apps put several formats on, one after another
        string? text = null;
        Retry(() => text = Clipboard.ContainsText() ? Clipboard.GetText() : null);
        saved = keep;
        Settle(true);
        if (keep == null) Retry(Clipboard.Clear);   // it was empty before
        return text;
    }

    /// <summary>Puts the user's clipboard back now (<paramref name="restore"/>), or leaves the dictation on it.</summary>
    public static void Settle(bool restore)
    {
        timer?.Stop();
        var previous = saved;
        saved = null;
        if (restore && previous != null) Retry(() => Clipboard.SetDataObject(previous, true));
    }

    static DataObject? Snapshot()
    {
        try
        {
            var current = Clipboard.GetDataObject();
            if (current == null) return null;
            var copy = new DataObject();
            foreach (var format in current.GetFormats(false))
            {
                try
                {
                    var data = current.GetData(format, false);
                    if (data != null) copy.SetData(format, false, data);
                }
                catch (Exception) { }   // formats that can't be read back are dropped
            }
            return copy.GetFormats().Length > 0 ? copy : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Another app may hold the clipboard for a moment.</summary>
    static void Retry(Action action)
    {
        for (int i = 0; i < 5; i++)
        {
            try { action(); return; }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(30); }
        }
    }
}
