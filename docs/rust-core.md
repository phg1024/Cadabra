# The shared core (Rust)

Cadabra's Mac app (Swift) and Windows app (C#) carry the same logic twice: the dictation keys, what happens to a
dictation from the key press to the text in the field, learned fixes, text diffs, the phonetic match, the hotword
decoder, the corrector's prompts and checks. When the two copies drift, the apps behave differently. In 1.5.10, a
dictation came out twice on the Mac but not on Windows. That logic moves, one piece at a time, into one Rust
library that both apps call.

What stays native: everything that talks to the system. That covers global hotkeys, reading the focused field
(Accessibility / UI Automation), the clipboard, synthetic keys, audio, and the windows (the bar, the menu, the
settings). The speech and language models stay in the C/C++ libraries both apps already share (sherpa-onnx,
onnxruntime, llama.cpp).

## Shape: events in, actions out

The core never touches the keyboard, the field or the clock. The app tells it what happened (a key went down, a
partial transcript came in, the field shows this before the caret, it is now t seconds) and it answers what to do
(open the microphone, delete 3 characters and insert these, leave the field alone and copy the text). The app then
does exactly that. So the core runs in tests on its own, and both apps run the same scenario files:

- `Tests/key-sequences.json`: the dictation keys (exists since 1.3, already shared).
- `Tests/dictation-scenarios.json` (new): a dictation's life, including two dictations at once, cancelling,
  focus moving, and a field that doesn't show what was typed.

## Each dictation owns its state

A dictation gets an id when its recording starts. Everything about it lives in its own record in the core:

- whether its words are typed into the field as they come;
- what it typed there;
- since when the field hasn't shown that;
- where it is in its life: recording, recognizing, delivered, or cancelled.

The next recording can't change any of it. The app passes the id with every event about that dictation.

## Interface

A plain C ABI, the way both apps already call sherpa-onnx and llama.cpp:

- an opaque handle per state machine (`cadabra_keys_new`, `cadabra_keys_free`, ...);
- an event goes in as a small JSON string, the action comes back as a JSON string (`cadabra_free_string`).

JSON keeps the boundary free of struct-layout bugs between Rust, Swift and C#. These calls happen a few times per
second at most.

- Mac: a static library (`libcadabra_core.a`, arm64) linked into the app, with a module map like `CLlama`.
- Windows: `cadabra_core.dll` (x86_64-pc-windows-msvc) next to `Cadabra.exe`, called through P/Invoke.

`build.sh` and the Windows CI build it with cargo before the apps.

## Order

1. The crate, the build on both sides, and `KeyMachine`, which has the shared test file. This proves the whole
   path; then the Swift and C# KeyMachines go.
2. The dictation's life (`core/src/dictation.rs`, cases in `Tests/dictation-scenarios.json`): every recording
   gets an id and a record of what it typed into the field; every later event names that id, so a new recording
   can't touch an earlier one. The core decides, the app reads the field and does what it says:
   - The app reports the field as `{focus: same|moved|secure, before, selected}`: `before` is the text right
     before the caret (null when the app doesn't say).
   - Answers: `edit {backspaces, insert}` (backspaces count whole characters), `wait`, `queued` (an earlier one isn't in yet), `bar` (live typing over for
     this dictation), `retry {after}`, `copy` (leave the field alone), `paste`.
   - Rules: while something earlier is still on its way, a live one waits (`queued`, its words in the bar), then
     types all it has once that one is in; nothing is deleted unless the field shows exactly
     what was typed right before the caret; give up after 2 s without seeing it (plus 0.03 s for each key of the
     last edit, for apps slow with a long one); at the end wait up to 0.6 s (plus the same) for the last edit,
     then copy instead; a cancelled draft comes out only once the field shows it. Live typing that gave up only
     because the field was slow still gets its draft finished (or taken back) at the end if the field shows it
     then; one that gave up because the focus left never touches the field again.
   The Mac pastes the inserts (past an input method); Windows types them as Unicode characters.
3. Pure text logic, in batches, each with the existing tests of both sides merged into one case file:
   1. Text tools (`core/src/text.rs`, `cadabra_text` with an `op`, cases in `Tests/text-cases.json`): how text
      sounds (pinyin table and word list now in `core/resources/`, so the Mac no longer uses the system's
      transform and spell checker), what an edit changed, the repeated-ending fix, joining pieces, the text
      around the cursor. The apps keep their old function names as thin calls into the core.
   2. Learned fixes (`core/src/learned.rs`, the same `cadabra_text` call): when one is learned, which apply by
      themselves and how, what the model and the speech decoder are told, the vocabulary list. The apps keep the
      list and its file (ids, dates) and pass it in with each call; the core hands back the list afterwards.
   3. The corrector's prompts and output checks (`core/src/corrector.rs`): what the model is asked for
      correcting, translating and rewriting (both apps' prompts were the same text), the chat wrappers, and what
      of its answer goes through. The model itself stays in llama.cpp in each app.
   4. The hotword decoder (`core/src/hotwords.rs`): built once per word list (`cadabra_hotwords_new`, the words and
      the model's pieces as JSON), then each recording's whole score table goes in as floats
      (`cadabra_hotwords_decode`) and the token ids come back as JSON, or null to decode greedily. Same answers as
      the Swift version on 400 random score tables and 120 of the user's recordings, and as fast.
   5. Long recordings (`core/src/pieces.rs`): where to cut audio longer than 12 s (`cadabra_pieces`, the same
      quietest-moment rule both apps had) and, new, a 6 s window read around each cut, because a piece read on
      its own lost the syllables cut in half and ended with a full stop the speaker never made. Each read's tokens
      are placed in time by CTC alignment (`cadabra_ctc_times`), and the `stitch` op puts the reads together at a
      token two of them heard at the same moment. On 123 of the user's recordings over 12.5 s this found most of
      the lost words and dropped the stray stops; reading every piece with 1.5 s of context instead made the
      middles of the pieces worse.
   6. The word memory (`core/src/memory.rs`, `core/src/onnx.rs`): words the user corrected to, remembered by how
      they said them. Each remembered say is a few frames of SenseVoice's encoder output
      (`/encoder/tp_norm/Add_1_output_0`, which `cadabra_onnx_with_output` adds to the exported model as one more
      output). A new recording is searched for each say (subsequence DTW, cosine distance); a close match replaces
      what the model wrote there, if the model itself finds the word not much less likely there (CTC Viterbi of the
      word against the model's own best reading, per frame, at most 1.0). A less close match only goes to the
      correction model as a lead. `cadabra_memory_*` holds the memory the app reads with; `cadabra_study_*` reads
      the saved training recordings leave-one-out (each one with the says from all the others), drops words the
      model already gets right or that make more recordings worse than better, and gives a report and the memory to
      use. The Mac app runs the study about once a week and asks before using the result, only when at least 5 more
      recordings get better than worse.

      Measure it against what the app types, not the model. 1.5.22 compared with the model's own best reading
      and reported, on 1204 of the user's recordings, characters wrong 3.66% → 3.29%, 35 recordings better. But
      the app reads with the user's hotwords (`hotwords.rs`) and applies learned fixes first, and those already
      get 3.66% to 2.97%; most of the remembered words (plugin, codex, GitHub) were theirs. Since 1.5.23 the study
      gets the tokens the app reads (`tokens` in `cadabra_study_add`) and the learned fixes, and scores only what
      the memory adds: 2.96% → 2.95%, 3 recordings better, 1 worse, 2 words of 100 worth keeping. Both work where
      the model finds the word plausible, so for now the memory mostly repeats the hotwords; the study keeps
      looking as recordings accumulate.

Each step ships only when the Mac tests, the Windows tests and the Windows end-to-end run pass with the old copy
removed.
