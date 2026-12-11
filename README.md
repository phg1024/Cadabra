<p align="center">
  <img src="docs/images/banner.jpg" width="640" alt="Cadabra">
</p>

<h1 align="center">Cadabra</h1>

<p align="center">
  <b>Say the word. AI does the rest.</b><br>
  Prompt your coding agent, draft a doc, answer a message: speaking is three times faster than typing, and your voice never leaves your Mac.<br>
  English · <a href="README.zh-CN.md">简体中文</a>
</p>

<p align="center">
  <a href="https://github.com/phg1024/Cadabra/releases/latest"><img alt="Download" src="https://img.shields.io/github/v/release/phg1024/Cadabra?label=download&color=6a5cf5&cacheSeconds=3600"></a>
  <img alt="macOS 15+" src="https://img.shields.io/badge/macOS-15%2B-black?logo=apple">
  <img alt="Apple silicon" src="https://img.shields.io/badge/Apple%20silicon-required-black">
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-blue"></a>
  <a href="https://github.com/sponsors/phg1024"><img alt="Sponsor" src="https://img.shields.io/badge/sponsor-%E2%9D%A4-ea4aaa?logo=githubsponsors"></a>
  <a href="https://buymeacoffee.com/phg1024"><img alt="Buy Me a Coffee" src="https://img.shields.io/badge/Buy%20Me%20a%20Coffee-ffdd00?logo=buymeacoffee&logoColor=black"></a>
</p>

Cadabra (called MyWisper before 1.2) is a menu bar dictation app for macOS. Hold a shortcut (right Option by default), talk, let go — the text is typed into whatever app you're in. Speech recognition runs entirely on your Mac with [SenseVoice-Small](https://github.com/FunAudioLLM/SenseVoice) through [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx): no account, no cloud, no network access.

- **Chinese, English, Cantonese, Japanese, Korean**, and Chinese–English mixed in one sentence, detected automatically.
- **Fast**: a few seconds of speech is transcribed in about 50 ms on Apple silicon.
- **Private**: recognition never touches the network; audio stays in memory and is discarded after recognition.
- **Native**: SwiftUI, a small floating HUD with a live waveform, history, English and Chinese interface, and color themes (Dracula, Nord, Solarized and more).

<p align="center">
  <img src="docs/images/menu-light-en.png" width="340" alt="Menu bar window">
  &nbsp;
  <img src="docs/images/settings-en.png" width="420" alt="Settings">
</p>
<p align="center">
  <img src="docs/images/hud-recording-en.png" width="560" alt="Recording HUD">
</p>
<p align="center">
  <img src="docs/images/themes-en.png" width="760" alt="Color themes">
</p>

## Install

With [Homebrew](https://brew.sh): `brew install --cask phg1024/tap/cadabra` (Homebrew may ask you to trust the tap first: `brew trust phg1024/tap`). Then go on with step 2. Or:

1. Download `Cadabra-x.y.z.dmg` from [Releases](https://github.com/phg1024/Cadabra/releases/latest), open it and drag **Cadabra** into **Applications**.
2. **First launch.** Cadabra isn't signed with an Apple Developer ID yet, so macOS stops it the first time ("Apple could not verify…"). Click **Done**, then open **System Settings › Privacy & Security**, scroll down to *Security* and click **Open Anyway** next to Cadabra. You only do this once.
   <br>Or, in Terminal: `xattr -dr com.apple.quarantine /Applications/Cadabra.app`
3. The welcome window asks for two permissions:
   - **Microphone**: to hear you.
   - **Accessibility**: for the global shortcut and to paste the text at your cursor (it sends ⌘V).

**Windows (preview):** download `Cadabra-x.y.z-windows-x64.zip` from the same [Releases](https://github.com/phg1024/Cadabra/releases/latest), unzip it and run `Cadabra.exe` (if Windows warns about an unknown publisher: **More info › Run anyway**). Hold right Alt to talk. It's new and has only been tested on GitHub's Windows machines so far; see [windows/README.md](windows/README.md).
4. Optional: Settings › General › **Open at login**.

Requires macOS 15 or later on Apple silicon (M1 or newer).

## Use

- **Adaptive mode** (default): hold the key while you talk and release to finish, or tap it once to start and tap again when done.
- Other keys: left Option, right Command, left or right Control, or Fn. Easiest: Settings › General › **Record Key…** and press the key you want. (For Fn, set System Settings › Keyboard › "Press 🌐 key to" to "Do Nothing".)
- The microphone opens about 0.12 s after the key goes down, so shortcuts like ⌃C or ⌥E never trigger it; another key or a click right after the shortcut (within half a second) makes it a key combination, not a dictation. **esc** cancels, while recording or while the text is still being recognized.
- With AirPods or another Bluetooth headset in, Cadabra records with its microphone, like the rest of macOS. The headset switches to call mode first, which can take a few seconds: the bar says it is opening the microphone, and shows it is listening once it is. While recording, what the headset plays sounds muffled, and Music or Spotify is paused until you finish (Settings › General can turn that off; macOS asks once whether Cadabra may control them). Settings › General › Microphone picks a specific one.
- The text goes only where you were when you stopped talking: if you switched windows meanwhile, or a password field has focus, it is copied to the clipboard instead. Without Accessibility permission it is always copied.
- **Remote screens** (Screen Sharing, Apple Remote Desktop, Windows App, Screens, Jump Desktop, VNC Viewer, TeamViewer, AnyDesk, Parsec): the text goes to the other computer through the viewer's shared clipboard. Cadabra steps out of the viewer and back for a moment (Screen Sharing and Remote Desktop send the clipboard over only when they become active), then presses ⌘V; the menu bar may flicker. The text stays on the clipboard, so ⌘V pastes it again, and live text shows in the bar. Turn on the viewer's shared clipboard (in Remote Desktop and Screen Sharing: Edit › Use Shared Clipboard).
- **Terminals** (iTerm2, Terminal, Ghostty, WezTerm, kitty, Alacritty, Warp; on Windows, Windows Terminal, the console, PuTTY and the like): the words show in the bar while you talk and go in once, when you stop. A terminal is a screen that the shell or tmux redraws, not a field, so typing a draft into it and fixing it as you talk can't be done safely.
- Recent results are in the menu bar window (click to copy); the full, searchable history is under **All history**.
- **Learns from your fixes**: fix a word right where it was typed (within two minutes), or right-click it in All history › Correct, and Cadabra remembers it. Only changes that sound like what was heard count (a mishearing, not rewording). A fix made twice is applied automatically from then on, unless it would replace an ordinary English word; the correction model also uses your fixes as hints. Settings › **Vocabulary** lists your terms and everything it learned.
- **Remembers how you say your words** (Mac, with Keep recordings to train the speech model on): about once a week Cadabra checks, on your saved recordings, whether remembering how you said the words you corrected would get more of them right than your vocabulary and learned fixes already do (each recording read knowing only the others). Only if it clearly would does the menu point to a short report with one **Use it** button. So far your vocabulary does most of this already, so it rarely finds anything. Settings › **Vocabulary** › Word memory shows what's in use and can check now.
- **Favours your words**: where the model is unsure (不许 or *push*?), recognition leans toward your vocabulary, the English words you corrected to, and names in the text around the cursor (a colleague in the chat, a variable in the editor). What it heard clearly stays as it was. Settings › **Vocabulary**.
- **Rewrite by voice** (needs the correction model): select some text, hold **right ⌘** and say what to do with it ("translate to English", "make it more formal", "turn it into three bullet points"); when you let go, the selection is replaced. With nothing selected, it writes what you ask at the cursor. The key is in Settings › General › Shortcut.
- **Speak in any language, type English** (needs the correction model): turn on **Translate into English** in the menu (or Settings › General › Correction) and every dictation is first corrected as usual, then the corrected sentence is translated by the local model before it is pasted. English stays as it is; it adds about a second. If the translation fails, the corrected text is pasted.
- Interface language: Settings › General › **界面语言 / Language** (System, 简体中文, English).

## Privacy

- Nothing you say goes online. The only network access is optional: if you turn on **Correction** (Settings › General) and click **Download**, Cadabra downloads the Qwen model once from Hugging Face (pinned version, SHA-256 checked). Correction itself runs inside the app with llama.cpp. The optional **agent key** (Settings › Agent) hands your words to the agent plugin you installed; what it does with them is up to the plugin, which can reach only the hosts it declares (see [docs/plugins.md](docs/plugins.md)). **Check for Updates** (Settings › About) asks GitHub for the latest release only when you click it, or once a week if you turn that on; on the Mac it never downloads anything by itself (on Windows it downloads the new version and installs it when you click Restart and Update). Otherwise Cadabra opens no connections at all: check with `lsof -i -a -p $(pgrep -x Cadabra)`.
- Recognition works identically with networking blocked by a sandbox; the model ships inside the app.
- Dictated text is written to the clipboard as *this Mac only*, so Universal Clipboard doesn't send it to your other devices. The previous clipboard is restored after pasting (can be turned off).
- Stored on disk: the history at `~/Library/Application Support/Cadabra/history.json` (readable only by you; can be turned off or cleared), the fixes learned from your corrections in `learned.json` next to it (only the changed words), and your preferences. If you turn on Settings › General › **Keep recordings to train the speech model**, each dictation's audio and final text are kept in `Training/` for adapting the model to your voice. Audio is never written to disk, unless you turn on Settings › General › **Save recordings** (for tracking down recognition problems; kept in `Recordings/` next to the history).
- The GitHub / Sponsor / Buy Me a Coffee buttons in About open your browser only when clicked.

## Build from source

Needs Xcode (or the Command Line Tools) on an Apple silicon Mac, and Rust (`brew install rustup && rustup default stable`) for the shared core in `core/`.

```bash
git clone https://github.com/phg1024/Cadabra.git && cd Cadabra
./fetch-deps.sh        # sherpa-onnx 2.0.1 libraries and llama.cpp (built from source) into Vendor/, SenseVoice model into models/ (~1 GB)
./build.sh install     # builds build/Cadabra.app and copies it to ~/Applications
```

The first build creates a self-signed code signing certificate in `.signing/` (not in git). macOS ties the Microphone and Accessibility permissions to that certificate, so later builds keep them. Don't delete it.

Tests: `swift test` (a few seconds; `build.sh` runs it first, after building the core with `core/build-mac.sh`, which runs the core's own tests with `TEST=1`). `CADABRA_LLM_TESTS=1 swift test` also runs the correction model on cases it got wrong before (needs a model downloaded in Settings). What can't be tested automatically (the hotkey, pasting, microphones) is in [docs/manual-checks.md](docs/manual-checks.md).

Other tools: `Cadabra --transcribe a.wav [--language zh]` transcribes files; `Cadabra --snapshot <dir> [en|zh]` renders the UI to PNGs. `./release.sh 1.0.0` makes a release DMG (notarized when a Developer ID certificate is available).

## Support

Cadabra is free. If it saves you some typing, you can [sponsor on GitHub](https://github.com/sponsors/phg1024) or [buy me a coffee](https://buymeacoffee.com/phg1024). Bug reports and ideas are welcome in [Issues](https://github.com/phg1024/Cadabra/issues).

## Credits and license

Cadabra is released under the [MIT License](LICENSE).

- Speech model: **SenseVoice-Small** by FunAudioLLM (Tongyi Lab, Alibaba Group), under the [FunASR Model Open Source License 1.1](https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE); ONNX conversion by the sherpa-onnx project.
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (Apache-2.0) and [ONNX Runtime](https://github.com/microsoft/onnxruntime) (MIT).
- [llama.cpp](https://github.com/ggml-org/llama.cpp) (MIT) for the optional correction; the [Qwen4, Qwen3.6 or Qwen3.5](https://huggingface.co/Qwen) model (Apache-2.0) is downloaded only if you ask for it.

Full texts are in [ThirdParty/](ThirdParty/) and inside the app.
