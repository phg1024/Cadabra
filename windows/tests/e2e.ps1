# End-to-end test of the Windows app on a real desktop (GitHub's Windows runners have one):
# start Cadabra with a WAV file standing in for the microphone, put a text box in front, press and release
# the dictation key the way a person would, and check the words land in the box. Screenshots and the log go
# to $OutDir.
param(
    [Parameter(Mandatory)] [string] $App,          # Cadabra.exe (published)
    [Parameter(Mandatory)] [string] $Target,       # TestTarget.exe
    [Parameter(Mandatory)] [string] $ModelDir,     # the SenseVoice model folder
    [Parameter(Mandatory)] [string] $Golden,       # tests/golden.json
    [string] $LlmModel = '',                       # a small GGUF for the rewrite key (skipped without one)
    [string] $OutDir = "$PWD/e2e-out"
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $OutDir | Out-Null
$data = Join-Path $OutDir 'data'
New-Item -ItemType Directory -Force $data | Out-Null
$audioRoot = Split-Path -Parent (Resolve-Path $Golden)
$cases = Get-Content $Golden -Raw -Encoding UTF8 | ConvertFrom-Json
$expected = ($cases | Where-Object { $_.file -eq 'audio/github.wav' -and $_.hotwords -eq '' }).text

Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class CadabraKeys {
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct U { [FieldOffset(0)] public MOUSEINPUT m; [FieldOffset(0)] public KEYBDINPUT k; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public U u; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    public static void Key(ushort vk, bool up, bool extended) {
        var i = new INPUT { type = 1 };
        i.u.k.vk = vk;
        i.u.k.flags = (up ? 2u : 0u) | (extended ? 1u : 0u);
        SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT)));
    }
    public static string Foreground() { var s = new System.Text.StringBuilder(256); GetWindowText(GetForegroundWindow(), s, 256); return s.ToString(); }
}
'@

function Shot([string] $name) {
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bitmap = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
    $bitmap.Save((Join-Path $OutDir "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bitmap.Dispose()
}

function WaitFor([scriptblock] $condition, [int] $seconds, [string] $what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 200
    }
    throw "timed out waiting for $what"
}

$log = Join-Path $OutDir 'cadabra.log'
$box = Join-Path $OutDir 'box.txt'
# The test window rewrites box.txt as the text changes, and Cadabra appends to its log. Both are read sharing
# them for writing: ReadAllText doesn't, and the window's write that met such a read threw (its error dialog then
# took the focus mid-dictation, leaving half a draft in the box); Cadabra drops a log line it can't write.
# A read that meets a write is tried again.
function SharedText([string] $path) {
    for ($i = 0; $i -lt 10; $i++) {
        try {
            if (-not (Test-Path $path)) { return '' }
            $file = [System.IO.File]::Open($path, 'Open', 'Read', [System.IO.FileShare]'ReadWrite, Delete')
            try { return (New-Object System.IO.StreamReader($file, [System.Text.Encoding]::UTF8)).ReadToEnd() } finally { $file.Dispose() }
        }
        catch [System.IO.IOException] { Start-Sleep -Milliseconds 50 }
    }
    return ''
}
function BoxText { SharedText $box }
function LogText { SharedText $log }

# The recording bar goes just above the text being written into: the app logs what it found ("bar above the
# text at x,y wxh"); that has to be inside the field that has the focus, as UI Automation sees it from here.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class CadabraBar {
    delegate bool Visit(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    // The bar (Cadabra's visible layered window) and whether it is above the window in front: windows are
    // listed from the top of the z-order down.
    public static string Find(int pid) {
        IntPtr front = GetForegroundWindow(), bar = IntPtr.Zero; int index = 0, barAt = -1, frontAt = -1;
        EnumWindows((h, _) => {
            uint owner; GetWindowThreadProcessId(h, out owner);
            if (h == front) frontAt = index;
            if (barAt < 0 && owner == pid && IsWindowVisible(h) && (GetWindowLong(h, -20) & 0x80000) != 0) { bar = h; barAt = index; }
            index++;
            return true;
        }, IntPtr.Zero);
        if (bar == IntPtr.Zero) return "";
        RECT r; GetWindowRect(bar, out r);
        return r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom + "," + (barAt < frontAt ? "above" : "below");
    }
}
'@
function BarCheck([string] $where) {
    $lines = [regex]::Matches((LogText), 'bar (above the (\w+) at (-?\d+),(-?\d+) (\d+)x(\d+)|at the bottom[^\r\n]*)')
    if ($lines.Count -eq 0) { return "bar ($where): nothing in the log" }
    $m = $lines[$lines.Count - 1]
    if (-not $m.Groups[2].Success) { return "bar ($where): $($m.Value)" }
    $field = [System.Windows.Automation.AutomationElement]::FocusedElement.Current.BoundingRectangle
    $x = [int]$m.Groups[3].Value + [int]$m.Groups[5].Value / 2; $y = [int]$m.Groups[4].Value + [int]$m.Groups[6].Value / 2
    if ($x -lt $field.Left - 4 -or $x -gt $field.Right + 4 -or $y -lt $field.Top - 4 -or $y -gt $field.Bottom + 4) {
        return "bar ($where): $($m.Value), not in the focused field at $($field.Left),$($field.Top) $($field.Width)x$($field.Height)"
    }
    # And the bar itself: on screen, next to that, above the window in front.
    $found = [CadabraBar]::Find($cadabra.Id)
    if (-not $found) { return "bar ($where): no bar window on screen" }
    $b = $found.Split(',')
    $ay = [int]$m.Groups[4].Value; $ah = [int]$m.Groups[6].Value
    if ($b[4] -ne 'above') { return "bar ($where): the bar at $found is behind the window in front" }
    if ([int]$b[2] -lt $field.Left -or [int]$b[0] -gt $field.Right -or [int]$b[3] -lt $ay - 120 -or [int]$b[1] -gt $ay + $ah + 120) {
        return "bar ($where): the bar at $found isn't next to $($m.Value)"
    }
    Write-Host "bar ($where): ok, $($m.Value) in the field at $($field.Left),$($field.Top) $($field.Width)x$($field.Height); bar window $found"
    return $null
}

# Settings as a first-time user would have them, minus the welcome balloon and sounds.
'{ "onboarded": true, "sounds": false }' | Set-Content -Encoding UTF8 (Join-Path $data 'settings.json')
$env:CADABRA_DATA_DIR = $data
$env:CADABRA_LOG = $log
$env:CADABRA_MODEL_DIR = $ModelDir
$env:CADABRA_TEST_AUDIO = Join-Path $audioRoot 'audio/github.wav'
$env:CADABRA_DEBUG_LIVE = '1'   # the live text's steps go to the log

$failures = @()
$cadabra = Start-Process -FilePath $App -PassThru
$targetProcess = $null
try {
    WaitFor { (LogText) -match ' ready' } 90 'the speech model to load'
    # As a person would, not in the same instant: by then the app has made its first, slow UI Automation query.
    WaitFor { (LogText) -match 'UI Automation ready' } 20 'UI Automation'
    Write-Host "Cadabra is ready ($(([regex]::Match((LogText), 'UI Automation ready in \d+ ms')).Value))"
    $targetProcess = Start-Process -FilePath $Target -ArgumentList "`"$box`"" -PassThru
    WaitFor { ([CadabraKeys]::Foreground()) -eq 'Cadabra test target' } 20 'the test window to come to the front'
    Start-Sleep -Milliseconds 800
    Shot '0-ready'

    # 1. Hold right Alt, talk, release: the words so far are typed while talking, and the final text
    #    takes their place.
    [CadabraKeys]::Key(0xA5, $false, $true)
    Start-Sleep -Milliseconds 1500
    Shot '1-recording'
    if ($problem = BarCheck 'text box') { $failures += $problem }
    Start-Sleep -Milliseconds 1400
    $draft = BoxText
    if ($draft.Length -eq 0) { $failures += 'live preview: nothing was typed while talking' } else { Write-Host "live preview: ok ($draft)" }
    Shot '1b-live'
    Start-Sleep -Milliseconds 100
    [CadabraKeys]::Key(0xA5, $true, $true)
    Start-Sleep -Milliseconds 300
    Shot '2-transcribing'
    try {
        WaitFor { (BoxText) -eq $expected } 30 'the dictated text in the box'
        Write-Host "hold to talk: ok ($(BoxText))"
    } catch {
        $failures += "hold to talk: box has '$(BoxText)', expected '$expected'"
    }
    Shot '3-typed'
    Start-Sleep -Milliseconds 1500

    # 2. Tap to start, tap again to finish: a second dictation goes after the first.
    $before = BoxText
    [CadabraKeys]::Key(0xA5, $false, $true); Start-Sleep -Milliseconds 60; [CadabraKeys]::Key(0xA5, $true, $true)
    Start-Sleep -Milliseconds 2500
    Shot '4-tapped'
    [CadabraKeys]::Key(0xA5, $false, $true); Start-Sleep -Milliseconds 60; [CadabraKeys]::Key(0xA5, $true, $true)
    try {
        WaitFor { (BoxText) -eq ($before + $expected) } 30 'the second dictation'
        Write-Host 'tap to start: ok'
    } catch {
        $failures += "tap to start: box has '$(BoxText)', expected '$before$expected'"
    }
    Start-Sleep -Milliseconds 1500

    # 3. Esc while recording cancels: what was typed meanwhile comes out again.
    $before = BoxText
    [CadabraKeys]::Key(0xA5, $false, $true)
    Start-Sleep -Milliseconds 2200
    [CadabraKeys]::Key(0x1B, $false, $false); [CadabraKeys]::Key(0x1B, $true, $false)
    Start-Sleep -Milliseconds 200
    [CadabraKeys]::Key(0xA5, $true, $true)
    Start-Sleep -Milliseconds 4000
    if ((BoxText) -ne $before) { $failures += "esc: text changed to '$(BoxText)'" }
    elseif ((LogText) -notmatch 'cancelled') { $failures += 'esc: the log has no cancel' }
    else { Write-Host 'esc cancels: ok' }
    Shot '5-cancelled'

    # 4. Alt used for something else (Alt+F with right Alt) is not a dictation.
    $before = BoxText
    $recordings = ([regex]::Matches((LogText), 'recording')).Count
    [CadabraKeys]::Key(0xA5, $false, $true); Start-Sleep -Milliseconds 200
    [CadabraKeys]::Key(0x46, $false, $false); [CadabraKeys]::Key(0x46, $true, $false)
    Start-Sleep -Milliseconds 200; [CadabraKeys]::Key(0xA5, $true, $true)
    Start-Sleep -Milliseconds 3000
    if ((BoxText).Length -gt $before.Length + 2) { $failures += "chord: a dictation was typed ('$(BoxText)')" } else { Write-Host 'chord is not a dictation: ok' }

    # 5. The rewrite key with the correction model: select everything, hold right Ctrl, say what to do
    #    (here the same recording), release: the selection is replaced by the model's answer.
    if ($LlmModel) {
        Stop-Process -Id $cadabra.Id -Force
        $cadabra.WaitForExit()
        '{ "onboarded": true, "sounds": false, "correction": true, "correctionModel": "qwen4B" }' | Set-Content -Encoding UTF8 (Join-Path $data 'settings.json')
        $env:CADABRA_LLM_MODEL = $LlmModel
        $readies = ([regex]::Matches((LogText), ' ready')).Count
        $cadabra = Start-Process -FilePath $App -PassThru
        WaitFor { ([regex]::Matches((LogText), ' ready')).Count -gt $readies } 90 'Cadabra to start again'
        WaitFor { ([CadabraKeys]::Foreground()) -eq 'Cadabra test target' } 20 'the test window in front'
        Start-Sleep -Milliseconds 3000   # the model loads meanwhile; the rewrite waits for it anyway
        $before = BoxText
        [CadabraKeys]::Key(0xA2, $false, $false); [CadabraKeys]::Key(0x41, $false, $false)
        [CadabraKeys]::Key(0x41, $true, $false); [CadabraKeys]::Key(0xA2, $true, $false)
        Start-Sleep -Milliseconds 500
        [CadabraKeys]::Key(0xA3, $false, $true)
        Start-Sleep -Milliseconds 1500
        Shot '6-rewrite-recording'
        Start-Sleep -Milliseconds 1500
        [CadabraKeys]::Key(0xA3, $true, $true)
        Start-Sleep -Milliseconds 1500
        Shot '7-rewriting'
        try {
            WaitFor { (LogText) -match 'rewrote \d+ characters' -or (LogText) -match 'rewrite failed' } 150 'the rewrite'
            Start-Sleep -Milliseconds 1500
            $m = [regex]::Match((LogText), 'rewrote (\d+) characters into (\d+)')
            if (-not $m.Success) { $failures += 'rewrite: failed (see the log)' }
            elseif ([int]$m.Groups[1].Value -ne $before.Length) { $failures += "rewrite: read $($m.Groups[1].Value) selected characters, the box had $($before.Length)" }
            elseif ((BoxText) -eq $before -or (BoxText).Length -eq 0) { $failures += "rewrite: the box wasn't replaced ('$(BoxText)')" }
            else { Write-Host "rewrite key: ok ($(BoxText))" }
        } catch {
            $failures += "rewrite: $_"
        }
        Shot '8-rewritten'
    }

    # 6. In a web page (Chromium, as in browsers and Electron apps), where the old placement found nothing at the
    #    end of the text: the bar goes above the textarea.
    Stop-Process -Id $targetProcess.Id -Force
    $targetProcess.WaitForExit()
    $webBox = Join-Path $OutDir 'web.txt'
    $targetProcess = Start-Process -FilePath $Target -ArgumentList "`"$webBox`"", '--web' -PassThru
    try {
        WaitFor { (Test-Path "$webBox.ready") -and ([CadabraKeys]::Foreground()) -eq 'Cadabra web target' } 40 'the web page'
        Start-Sleep -Milliseconds 1000
        [CadabraKeys]::Key(0xA5, $false, $true)
        Start-Sleep -Milliseconds 1500
        Shot '10-web-recording'
        if ($problem = BarCheck 'web page') { $failures += $problem }
        [CadabraKeys]::Key(0x1B, $false, $false); [CadabraKeys]::Key(0x1B, $true, $false)
        Start-Sleep -Milliseconds 200
        [CadabraKeys]::Key(0xA5, $true, $true)
        Start-Sleep -Milliseconds 1500
    } catch {
        $failures += "web page: $_"
    }
} finally {
    Shot '9-end'
    if ($cadabra -and -not $cadabra.HasExited) { Stop-Process -Id $cadabra.Id -Force }
    if ($targetProcess -and -not $targetProcess.HasExited) { Stop-Process -Id $targetProcess.Id -Force }
    if (Test-Path "$box.front.log") { Write-Host '--- test window took the focus back ---'; Write-Host ([System.IO.File]::ReadAllText("$box.front.log")) }
    Write-Host '--- cadabra.log ---'
    Write-Host (LogText)
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host "FAIL: $_" }
    exit 1
}
Write-Host 'end-to-end: all passed'
