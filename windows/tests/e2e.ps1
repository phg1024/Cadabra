# End-to-end test of the Windows app on a real desktop (GitHub's Windows runners have one):
# start Cadabra with a WAV file standing in for the microphone, put a text box in front, press and release
# the dictation key the way a person would, and check the words land in the box. Screenshots and the log go
# to $OutDir.
param(
    [Parameter(Mandatory)] [string] $App,          # Cadabra.exe (published)
    [Parameter(Mandatory)] [string] $Target,       # TestTarget.exe
    [Parameter(Mandatory)] [string] $ModelDir,     # the SenseVoice model folder
    [Parameter(Mandatory)] [string] $Golden,       # tests/golden.json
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
function BoxText { if (Test-Path $box) { [System.IO.File]::ReadAllText($box) } else { '' } }
function LogText { if (Test-Path $log) { [System.IO.File]::ReadAllText($log) } else { '' } }

# Settings as a first-time user would have them, minus the welcome balloon and sounds.
'{ "onboarded": true, "sounds": false }' | Set-Content -Encoding UTF8 (Join-Path $data 'settings.json')
$env:CADABRA_DATA_DIR = $data
$env:CADABRA_LOG = $log
$env:CADABRA_MODEL_DIR = $ModelDir
$env:CADABRA_TEST_AUDIO = Join-Path $audioRoot 'audio/github.wav'

$failures = @()
$cadabra = Start-Process -FilePath $App -PassThru
$targetProcess = $null
try {
    WaitFor { (LogText) -match ' ready' } 90 'the speech model to load'
    Write-Host 'Cadabra is ready'
    $targetProcess = Start-Process -FilePath $Target -ArgumentList "`"$box`"" -PassThru
    WaitFor { ([CadabraKeys]::Foreground()) -eq 'Cadabra test target' } 20 'the test window to come to the front'
    Start-Sleep -Milliseconds 800
    Shot '0-ready'

    # 1. Hold right Alt, talk, release: the words go into the box.
    [CadabraKeys]::Key(0xA5, $false, $true)
    Start-Sleep -Milliseconds 1500
    Shot '1-recording'
    Start-Sleep -Milliseconds 1500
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
        WaitFor { (BoxText).Length -gt $before.Length } 30 'the second dictation'
        Start-Sleep -Milliseconds 500
        $added = (BoxText).Substring($before.Length)
        if ($added -ne $expected) { $failures += "tap to start: added '$added', expected '$expected'" } else { Write-Host 'tap to start: ok' }
    } catch {
        $failures += "tap to start: nothing was added ($(BoxText))"
    }
    Start-Sleep -Milliseconds 1500

    # 3. Esc while recording cancels: nothing is typed.
    $before = BoxText
    [CadabraKeys]::Key(0xA5, $false, $true)
    Start-Sleep -Milliseconds 1200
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
} finally {
    Shot '9-end'
    if ($cadabra -and -not $cadabra.HasExited) { Stop-Process -Id $cadabra.Id -Force }
    if ($targetProcess -and -not $targetProcess.HasExited) { Stop-Process -Id $targetProcess.Id -Force }
    Write-Host '--- cadabra.log ---'
    Write-Host (LogText)
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host "FAIL: $_" }
    exit 1
}
Write-Host 'end-to-end: all passed'
