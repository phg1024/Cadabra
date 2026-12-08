# Cadabra for Windows

Dictation that runs on your own PC, like the Mac app: hold a key, talk, let go, and the words are typed
where the cursor is. Speech is recognized by SenseVoice-Small on this computer; an optional local Qwen
model checks the text for misheard words. Neither the audio nor the text leaves the computer.

**Status: preview** (first released with Cadabra 1.5.0). It builds and passes its tests on GitHub's
Windows machines (see below), but it hasn't been used much on real Windows PCs yet.

## Using it

1. Download `Cadabra-x.y.z-windows-x64.zip` from [Releases](https://github.com/phg1024/Cadabra/releases/latest)
   (or a newer build from the latest run of the [Windows workflow](../../actions/workflows/windows.yml),
   under Artifacts), unzip it anywhere, and run `Cadabra.exe`. Nothing to install; .NET is included.
   Needs 64-bit Windows 10 or 11.
2. Windows may warn that the app is from an unknown publisher (it isn't signed): **More info › Run anyway**.
3. Cadabra sits in the tray (the notification area). Hold **right Alt**, talk, release. Or tap right Alt
   to start and tap it again when you're done. **Esc** cancels. The words show up in the field while you
   talk and are replaced by the final text when you stop (Settings can show them in the bar instead).
4. **Rewrite by voice** (needs the correction model): select some text, hold **right Ctrl** and say what to
   do ("translate to English", "make it more formal", "three bullet points"); when you let go, the
   selection is replaced. With nothing selected, it writes what you ask at the cursor.
5. Click the tray icon for Settings: the keys (right Alt, right Ctrl, left Alt or left Ctrl), how they
   trigger, where the words show while talking, the language, the microphone, your words, and correction.

What it does the same way as on the Mac:

- the same speech model and decoding, with your words favoured (checked: it gives the Mac version's exact
  transcripts on the test recordings in `tests/golden.json`)
- reading the text around the cursor for names and terms (UI Automation; password fields are skipped)
- the optional correction model (the same Qwen downloads: Qwen4 for 64 GB of memory or more, Qwen3.6 for 48 GB, a 4B model below), with the same checks on its answers; when it doesn't fit on the GPU, the experts stay in system memory
- learning from your fixes right after a dictation, and from fixes made in History; `learned.json` has the
  same format, so the Mac's file can be copied to `%APPDATA%\Cadabra`
- the live preview while talking (typed into the field, or shown in the bar) and the rewrite key

Updates: Settings › About › **Check for Updates**, or turn on **Check automatically once a week** (off
unless you turn it on). A newer release is downloaded in the background, checked against the SHA-256
GitHub lists for it, and unpacked in `%LOCALAPPDATA%\Cadabra\Updates`; the tray then offers **Restart and
Update**, which copies the new files over the program folder and starts it again. Settings, history and
models are kept. If the program folder can't be written to (under Program Files, say), it opens the
unpacked folder for you to copy by hand.

Not there yet: agent plugins, color themes, choosing the key by pressing it.

Files: settings, history and learned fixes in `%APPDATA%\Cadabra`; downloaded models and the log in
`%LOCALAPPDATA%\Cadabra`.

## Building

Needs the .NET 10 SDK, PowerShell 7, and Rust (rustup with the MSVC toolchain) for the shared core in `core/`
at the top of the repository: building `Cadabra.Core` runs cargo and puts `cadabra_core.dll` next to the app.

```powershell
./windows/fetch-deps.ps1            # the speech model and llama.cpp into windows/deps
dotnet test windows/tests/Cadabra.Core.Tests
dotnet publish windows/src/Cadabra -c Release -o out/app
```

`src/Cadabra.Core` is plain .NET (speech, the hotword decoder, correction, learning) plus the calls into the
shared core (see [docs/rust-core.md](../docs/rust-core.md)); `src/Cadabra` is the Windows app (tray, keyboard hook, microphone, typing); `src/Cadabra.Cli`
transcribes files and runs the correction model from the command line.

## How it's tested

`.github/workflows/windows.yml` runs on `windows-latest`:

- the unit tests, ported from the Mac version's
- `cadabra-cli golden`: every recording in `tests/golden.json` must come out exactly as the Mac version
  transcribed it, with and without hotwords
- the correction model loads and answers (a tiny Qwen on the CPU)
- `tests/e2e.ps1` on the runner's desktop: Cadabra with a WAV file standing in for the microphone, a test
  window in front, and the key pressed and released by `SendInput`; the words must land in the window.
  Hold-to-talk, tap-to-start, Esc and Alt+F (not a dictation) are covered, with screenshots

The test recordings in `tests/audio` were made with macOS's speech synthesis.
