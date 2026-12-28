//! A dictation's life, from the recording to the text in the field. Each dictation gets an id when it starts
//! and keeps its own record here, so the next recording can't change anything about it.
//!
//! While the user talks, the words recognized so far may be typed into the field ("live") and kept up to date
//! as recognition changes its mind: delete back to where the old and the new text part, insert the rest. At
//! the end the draft is turned into the final text. The rule that keeps the user's own text safe: nothing is
//! deleted unless the field shows exactly what was typed right before the caret, with nothing selected. The
//! app reads the field and reports it (`Field`); this decides; the app does what comes back (`Action`).
//!
//! ```text
//! start ──▶ live (the app wants it) or not (the bar shows the words)
//! preview ──▶ edit │ wait (the last edit hasn't shown up yet) │ queued (an earlier dictation isn't in the field yet)
//!             │ bar (live typing stops for the rest of the recording)
//! stop (the key was released) ──▶ recognizing; answers what of it is in the field
//! deliver ──▶ edit (draft → final text) │ retry (the last edit is on its way) │ copy (draft left alone) │ paste (no draft)
//!
//! A field too slow to show a long edit in time stops live typing, but only until the end: if the field
//! shows the draft by then, the draft still becomes the final text (and a cancelled one still comes out).
//! Live typing that stopped because the focus left, or for a field that can't be read, never touches the
//! field again.
//!
//! One draft at a time: a recording started while an earlier dictation is still on its way to the field (being
//! recognized or corrected) waits, its words in the bar, and once that one is in, types all it has so far and
//! goes on live from there. The earlier one turns its draft into its final text right before the caret, so
//! nothing may be typed after that draft until then.
//! cancel ──▶ edit (the draft comes out) │ retry (once) │ none
//! ```

use std::collections::BTreeMap;

use serde::{Deserialize, Serialize};
use unicode_segmentation::UnicodeSegmentation;

/// How long the field may go without showing the typed words before live typing stops…
pub const GIVE_UP_AFTER: f64 = 2.0;
/// …and longer by this much for each key of the last edit (a backspace or a character): some apps take
/// their time with a long one, as when recognition changes its mind about the start of a long sentence.
pub const PER_KEY: f64 = 0.03;
/// At the end, how long to wait for the last edit to show up before leaving the field alone (and `PER_KEY`
/// more for each of its keys).
pub const FINISH_WAIT: f64 = 0.6;
/// How often to look again meanwhile.
pub const FINISH_POLL: f64 = 0.06;
/// A cancelled draft that isn't there yet gets one more look after this.
pub const CLEAR_RETRY: f64 = 0.4;
/// A dictation still recognizing this long after its recording ended was dropped without a word from the app.
pub const ABANDONED_AFTER: f64 = 600.0;

/// What the app sees in the field the dictation started in, when asked.
#[derive(Clone, Debug, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Field {
    pub focus: Focus,
    /// The text right before the caret (up to a few thousand characters), or none when the app doesn't say
    /// where its caret is or what's before it.
    pub before: Option<String>,
    /// Something is selected (rather than a plain caret).
    #[serde(default)]
    pub selected: bool,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Focus {
    /// The app the dictation started in is still in front.
    #[default]
    Same,
    /// Another app is in front, or (where it can tell) another field.
    Moved,
    /// A password field has the focus.
    Secure,
}

#[derive(Clone, Debug, PartialEq, Deserialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum Event {
    /// A recording starts. `live_wanted`: the user has live text in the field, the text gets pasted, it's a
    /// dictation (not a rewrite or a question), and there is a field to type into.
    #[serde(rename_all = "camelCase")]
    Start { live_wanted: bool },
    /// The words recognized so far.
    Preview { id: u64, text: String, field: Field },
    /// The recording ended; recognizing the whole of it.
    Stop { id: u64 },
    /// The final text. Asked again after `Retry`, with the field as it is then.
    Deliver { id: u64, text: String, field: Field },
    /// Dropped (cancelled, nothing heard, recognition failed): the draft, if any, comes out of the field.
    Cancel { id: u64, field: Field },
}

#[derive(Clone, Debug, PartialEq, Serialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum Action {
    /// Started: `live` says whether its words go into the field as they come.
    Started { id: u64, live: bool },
    /// Stopped: `typed` is what of it is in the field now (not context for the corrector: it's this dictation).
    Stopped { typed: String },
    None,
    /// Press backspace this many times (whole characters), then insert `insert` at the caret. `last`: this
    /// dictation won't type again, so the clipboard can go back as after any paste.
    Edit { backspaces: usize, insert: String, last: bool },
    /// The field doesn't show the last edit yet: leave it alone this time.
    Wait,
    /// Show the words in the recording bar instead; live typing has stopped for this dictation.
    Bar,
    /// Show the words in the recording bar for now: an earlier dictation isn't in the field yet. Ask again with
    /// the next words; they go into the field once it is.
    Queued,
    /// Ask again (the same event, with the field as it is then) after this many seconds.
    Retry { after: f64 },
    /// The draft is in a field that can't be reached or doesn't show it before the caret: leave the field as it
    /// is and put the whole text on the clipboard. Deleting blind could take the user's own words.
    Copy,
    /// Nothing of this dictation is in the field: paste the whole text as usual.
    Paste,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Stage {
    Recording,
    Recognizing,
}

#[derive(Clone, Debug)]
struct Dictation {
    stage: Stage,
    /// Not typing live (never was, or gave up): nothing more is typed while recording.
    stopped: bool,
    /// Stopped only because the field was slow to show the draft: at the end it may still be finished.
    lagging: bool,
    /// Keys of the last edit (backspaces and characters), for how long to wait for it.
    last_keys: usize,
    /// What this dictation has put in the field.
    typed: String,
    /// Since when the field hasn't shown `typed` before the caret.
    unconfirmed_since: Option<f64>,
    /// The final text waits for the field until then.
    deliver_deadline: Option<f64>,
    /// The cancelled draft got its second look scheduled.
    clear_retried: bool,
    /// When the recording ended (started, until then).
    stopped_at: f64,
}

#[derive(Default)]
pub struct Dictations {
    next: u64,
    records: BTreeMap<u64, Dictation>,
}

impl Dictations {
    pub fn new() -> Self {
        Self::default()
    }

    /// Dictations started and not yet delivered or cancelled.
    pub fn pending(&self) -> usize {
        self.records.len()
    }

    /// `now`: seconds on a clock that only goes forward, the same one for every event.
    pub fn handle(&mut self, event: Event, now: f64) -> Action {
        match event {
            Event::Start { live_wanted } => {
                // A recording that never got its stop (the app lost track of it) can't still be going now; one
                // recognizing for this long was dropped without a word. Neither may block live typing for good.
                self.records.retain(|_, d| match d.stage {
                    Stage::Recording => false,
                    Stage::Recognizing => now - d.stopped_at < ABANDONED_AFTER,
                });
                // While something earlier is still on its way to the field, this one waits to type (see preview).
                let live = live_wanted;
                self.next += 1;
                let id = self.next;
                self.records.insert(
                    id,
                    Dictation {
                        stage: Stage::Recording,
                        stopped: !live,
                        lagging: false,
                        last_keys: 0,
                        typed: String::new(),
                        unconfirmed_since: None,
                        deliver_deadline: None,
                        clear_retried: false,
                        stopped_at: now,
                    },
                );
                Action::Started { id, live }
            }
            Event::Preview { id, text, field } => {
                let earlier = self.records.range(..id).next().is_some();
                match self.records.get_mut(&id) {
                    Some(d) if d.stage == Stage::Recording => d.preview(text, &field, now, earlier),
                    _ => Action::Bar,
                }
            }
            Event::Stop { id } => match self.records.get_mut(&id) {
                Some(d) => {
                    d.stage = Stage::Recognizing;
                    d.stopped_at = now;
                    Action::Stopped { typed: d.typed.clone() }
                }
                None => Action::Stopped { typed: String::new() },
            },
            Event::Deliver { id, text, field } => {
                let Some(d) = self.records.get_mut(&id) else { return Action::Paste };
                let action = d.deliver(text, &field, now);
                if !matches!(action, Action::Retry { .. }) {
                    self.records.remove(&id);
                }
                action
            }
            Event::Cancel { id, field } => {
                let Some(d) = self.records.get_mut(&id) else { return Action::None };
                let action = d.clear(&field);
                if !matches!(action, Action::Retry { .. }) {
                    self.records.remove(&id);
                }
                action
            }
        }
    }
}

impl Dictation {
    /// `earlier`: a dictation that started before this one is still on its way to the field.
    fn preview(&mut self, text: String, field: &Field, now: f64, earlier: bool) -> Action {
        if self.stopped {
            return Action::Bar;
        }
        if field.focus != Focus::Same {
            return self.stop();
        }
        if self.typed.is_empty() && earlier {
            return Action::Queued;
        }
        if self.typed.is_empty() {
            // Only into a field that says where its caret is: elsewhere (remote desktops, terminals) a mistake
            // couldn't be seen. A selection is fine here: the first words replace it, as typing would.
            if field.before.is_none() {
                return self.stop();
            }
            return self.edit_to(text, false);
        }
        if shows(field, &self.typed) {
            self.unconfirmed_since = None;
            return self.edit_to(text, false);
        }
        // Most often the last edit hasn't landed yet: leave the field alone this time.
        let since = *self.unconfirmed_since.get_or_insert(now);
        if now - since > GIVE_UP_AFTER + PER_KEY * self.last_keys as f64 {
            let action = self.stop();
            self.lagging = true;
            action
        } else {
            Action::Wait
        }
    }

    fn deliver(&mut self, text: String, field: &Field, now: f64) -> Action {
        if self.typed.is_empty() {
            return Action::Paste;
        }
        if (self.stopped && !self.lagging) || field.focus != Focus::Same {
            return Action::Copy;
        }
        if shows(field, &self.typed) {
            return self.edit_to(text, true);
        }
        let wait = FINISH_WAIT + PER_KEY * self.last_keys as f64;
        let deadline = *self.deliver_deadline.get_or_insert(now + wait);
        if now < deadline { Action::Retry { after: FINISH_POLL } } else { Action::Copy }
    }

    fn clear(&mut self, field: &Field) -> Action {
        if self.typed.is_empty() || (self.stopped && !self.lagging) || field.focus != Focus::Same {
            return Action::None;
        }
        if shows(field, &self.typed) {
            return self.edit_to(String::new(), true);
        }
        if self.clear_retried {
            return Action::None;
        }
        self.clear_retried = true;
        Action::Retry { after: CLEAR_RETRY }
    }

    fn stop(&mut self) -> Action {
        self.stopped = true;
        self.lagging = false;
        Action::Bar
    }

    /// Only after `shows` found `typed` right before the caret (or with nothing typed yet).
    fn edit_to(&mut self, text: String, last: bool) -> Action {
        let (backspaces, insert) = edit(&self.typed, &text);
        self.last_keys = backspaces + insert.graphemes(true).count();
        self.typed = text;
        if backspaces == 0 && insert.is_empty() && !last {
            return Action::None;
        }
        Action::Edit { backspaces, insert, last }
    }
}

/// The field shows `typed` right before the caret, with nothing selected.
pub fn shows(field: &Field, typed: &str) -> bool {
    !field.selected && field.before.as_deref().is_some_and(|before| ends_with_typed(before, typed))
}

/// Whether the text before the caret ends in `typed`, as a field shows it: web fields turn spaces at the ends
/// into no-break spaces, lines may end in \r\n or \r, and a terminal pads each wide character with a NUL.
pub fn ends_with_typed(before: &str, typed: &str) -> bool {
    fn plain(s: &str) -> String {
        crate::text::without_cell_padding(s).replace('\u{00A0}', " ").replace("\r\n", "\n").replace('\r', "\n")
    }
    plain(before).ends_with(&plain(typed))
}

/// How to turn `from` into `to` at the caret: backspaces over the characters (grapheme clusters, as a
/// backspace takes them) after the part they share, then the rest of `to`.
pub fn edit(from: &str, to: &str) -> (usize, String) {
    let a: Vec<&str> = from.graphemes(true).collect();
    let b: Vec<&str> = to.graphemes(true).collect();
    let common = a.iter().zip(&b).take_while(|(x, y)| x == y).count();
    (a.len() - common, b[common..].concat())
}
