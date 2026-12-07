# Manual checks

`swift test` covers the logic: learning from edits, the checks around the correction model, the
waveform's pace, resampling, the clipboard swap, the stores. What it can't reach needs a person and a
real Mac. Run through this list before a release, and after changing the file named.

## Hotkey (HotkeyMonitor, AppModel)

Which press starts, finishes, latches or drops a recording is decided by `KeyMachine` and tested
without a keyboard: the cases are in `Tests/key-sequences.json`, run by both the Mac and the Windows
tests. Add a case there when the rules change. What's left for a person is whether the keys reach it:

- [ ] Hold the dictation key, speak, release: the text appears at the cursor.
- [ ] Toggle mode (Settings): press once to start, again to finish.
- [ ] Hold the key, speak, and (as if the release went missing) press it again: the recording ends and
  the text appears; esc isn't needed.
- [ ] Holding the key and pressing another (⌥A, ⌥-click) types the shortcut and doesn't dictate.
- [ ] Talking for a few seconds with the key held, then clicking somewhere: the recording goes on.
- [ ] esc while the HUD says it is recognizing: nothing is pasted, the HUD says cancelled.
- [ ] In Vim's insert mode, start dictating and press esc: the recording is cancelled and Vim is
      still in insert mode. In a browser dialog, the dialog stays open.
- [ ] Not recording, esc reaches the app as usual.

## Microphones (Microphones, AudioRecorder)

- [ ] `Cadabra --microphones` lists the inputs and marks the one Automatic picks.
- [ ] With AirPods in and Automatic: it records from the AirPods. The first time after music, the bar says
      it is opening the microphone (the switch to call mode, measured up to 8 s), then shows it is
      listening; the keyboard stays responsive meanwhile, and esc or a release during the wait cancels or
      finishes cleanly.
- [ ] A specific microphone picked: it records from that one, AirPods in or not.
- [ ] Music (or Spotify) playing: it pauses as soon as the recording starts and plays again after it,
      whether finished, cancelled with esc or dropped as a shortcut. Paused before: it stays paused.
      Not running: it isn't started. The first time, macOS asks to allow controlling it.
- [ ] With AirPods: after the release the music starts at once but barely audible, stays that way while
      the AirPods switch back from call mode (about 2.3 s, then one or two dropouts of 0.3–0.8 s with a
      0.13 s burst between them), then rises to the player's own volume in 1.5 s once the output has played
      for 0.4 s without a break. Pressing again during that: back to full volume, then paused.
- [ ] Pressing right after the key down (speaking at once): the first word is in the text (the microphone
      opens at the press; a shortcut closes it again).
- [ ] Other sound through speakers or headphones in music mode: turned down while recording and back to
      the same volume after. (AirPods in call mode can't be turned down by apps.)
- [ ] The picked microphone unplugged: it records from another one.
- [ ] The waveform moves about ten bars a second and follows your voice.
- [ ] "Typed into the field" (default): in TextEdit, Slack, Terminal and Vim's insert mode the words
      appear in the field as you talk and settle into the final text when you let go; the clipboard
      is yours again afterwards.
- [ ] Clicking into another window mid-sentence: nothing more is typed or deleted there; the bar
      shows the words instead. esc takes out what was typed.
- [ ] "In the recording bar": the words show in the bar instead.

## Pasting (TextInjector, ClipboardSwap)

- [ ] TextEdit, an Electron app (Slack, VS Code), Terminal: the text arrives once, complete.
- [ ] With "restore clipboard" on, what you had copied is back a moment later; also after two
      dictations in quick succession.
- [ ] Accessibility turned off: the text is copied instead, and the HUD says so.
- [ ] Stop dictating, switch to another app before the text arrives: it is copied, not pasted there.
- [ ] Focus in a password field (a login sheet, `sudo` in Terminal): nothing is pasted.
- [ ] Dictating with no text field focused: the dictation stays on the clipboard.

## Learning from edits (EditWatcher, LearnedFixes, TrainingData)

- [ ] Dictate into TextEdit, fix one misheard word within two minutes, click elsewhere: Settings ›
      Vocabulary shows it, and the training sample count includes an edited one.
- [ ] Type more after the dictation without fixing anything: nothing is learned.
- [ ] Rewrite a word into one that sounds nothing like it: nothing is learned.
- [ ] Fix the same word twice: the next dictation has it right before correction.

## Hotwords and context (HotwordDecoder, FocusContext)

- [ ] `Cadabra --transcribe a.wav` and `CADABRA_ASR=sherpa Cadabra --transcribe a.wav` agree on most
      recordings; `--hotwords "push, commit"` gets those words where the model was unsure.
- [ ] Dictating a name that appears just before the cursor (in TextEdit) writes it that way.

## Rewrite by voice (AppModel, Corrector.rewrite)

- [ ] Select a sentence in TextEdit, hold right ⌘, say "翻译成英文": the selection is replaced.
- [ ] In an Electron app (Slack) the selection is read by copying, and the clipboard comes back.
- [ ] Nothing selected: "写一句感谢的话" writes at the cursor.
- [ ] esc while the HUD says it is rewriting: nothing is pasted.

## Translate into English (AppModel, Corrector.translate)

- [ ] The menu's Translate into English switch shows only with correction on, and matches the one in Settings.
- [ ] On: a Chinese dictation is pasted in English, the HUD says it is translating; English stays as said.
- [ ] Live typing: the Chinese draft in the field is replaced by the English.
- [ ] Editing the English right after does not add learned fixes.
- [ ] Model resting (unused 15 min): the dictation waits for it to load, then comes out in English.

## Agent key (Agent)

With `examples/echo-agent` running and its plugin chosen in Settings › Agent:

- [ ] Hold the agent key: the plugin's window opens near the text at once, the orb follows the
      microphone, and the words appear in it as you talk.
- [ ] Let go: the words stay, editable; nothing is sent until Return; esc closes the window and the
      app you were in has the keyboard again.
- [ ] Return: the status shows the agent's activity, then the reply; 🔊 reads it aloud.
- [ ] The token (⚙︎) is kept across restarts; a wrong one is refused by `TOKEN=… agent.py`.
- [ ] A plugin whose page fetches a host not in its `hosts` gets a network error.
- [ ] A recording that hears nothing closes the window.

## Correction model (Corrector)

- [ ] Download starts, shows progress, can be cancelled.
- [ ] Switching to the other model mid-download cancels it and shows the new model's state.
- [ ] With a model bigger than a quarter of the memory (the 35B model on a 32 GB Mac): unused for 15
      minutes, Settings says the model was unloaded; the next recording loads it again, and that
      dictation comes out uncorrected rather than late. A smaller one stays loaded.
- [ ] With correction on, the menu says the model is ready; a dictation with a learned term comes
      out corrected. `CADABRA_LLM_TESTS=1 swift test` passes.

## Build (build.sh)

- [ ] After `./build.sh install`, Microphone and Accessibility are still granted.
