//! The rules for the dictation keys, in one place: which press starts, finishes, latches or drops a
//! recording. It only decides; the app does what it says (opens the microphone, shows the bar). Time comes
//! in from outside, so the rules can be tested without a keyboard: the cases are in Tests/key-sequences.json.
//!
//! ```text
//! idle ──down──▶ arming (the microphone opens) ──armed (0.12 s later)──▶ recording, held
//!                  │ up before that: a tap ──────▶ recording, latched (not with push to talk)
//!                  │ chord or esc ───────────────▶ idle (disarm: the microphone closes, nothing kept)
//! recording, held ──up──▶ stop (held long enough, or push to talk)
//!                      ──▶ latched (a short press with Adaptive; always with Press to start / stop)
//! recording ──down again──▶ stop      ──chord within 0.5 s of the press──▶ dropped silently
//! recording ──mic live (the first sound from the microphone)──▶ live: music turned down, the bar shows
//! ```

use serde::{Deserialize, Serialize};

/// What a recording is for: dictation, an instruction for rewriting the selection (the rewrite key), or a
/// request for the agent (the agent key).
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Mode {
    Dictate,
    Rewrite,
    Agent,
}

/// How the dictation key works (Settings): Adaptive, Push to talk, Press to start / stop.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Trigger {
    Auto,
    PushToTalk,
    Toggle,
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize)]
pub struct Recording {
    pub mode: Mode,
    /// Keeps going after the key is released; the next press ends it.
    pub latched: bool,
    /// The key that started it is still down.
    pub held: bool,
    #[serde(rename = "pressedAt")]
    pub pressed_at: f64,
    /// The microphone has sent sound. AirPods take up to seconds to switch to call mode first.
    pub live: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum Phase {
    Idle,
    /// The key is down and the microphone opens shortly, unless the key turns out to be a modifier.
    Arming {
        mode: Mode,
        trigger: Trigger,
        #[serde(rename = "pressedAt")]
        pressed_at: f64,
    },
    Recording(Recording),
}

#[derive(Clone, Copy, Debug, PartialEq, Deserialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum Event {
    Down {
        mode: Mode,
    },
    Up {
        mode: Mode,
    },
    /// Another key, modifier or click while a dictation key is down.
    Chord,
    /// `ARM_DELAY` after the press (scheduled on `Action::Arm`).
    Armed,
    /// The menu, tray or bar: start a latched dictation, or finish.
    Toggle,
    /// Finish the recording, if there is one (the bar, the time limit).
    Finish,
    Cancel {
        silently: bool,
    },
    /// The microphone didn't open.
    StartFailed,
    /// The first sound from the microphone.
    MicLive,
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum Action {
    None,
    /// Open the microphone now, so the first word is kept, and send `Armed` after `ARM_DELAY`.
    Arm,
    /// The press wasn't for dictation (a shortcut, esc): close the microphone, drop what it heard.
    Disarm,
    Start {
        mode: Mode,
        latched: bool,
    },
    /// `missed_release`: pressed again while it still looked held, so its release never came.
    Stop {
        #[serde(rename = "missedRelease")]
        missed_release: bool,
    },
    Cancel {
        silently: bool,
    },
    /// Now latched: the hint changes to "press again to finish".
    Latch,
    /// The microphone is live: turn music down, and the start sound and the bar can come.
    Live,
}

pub const ARM_DELAY: f64 = 0.12;
/// A press shorter than this (with Adaptive) is a tap: recording keeps going after the release.
pub const HOLD_THRESHOLD: f64 = 0.35;
/// Another key or a click this soon after the dictation key means it was a modifier (⌥E, ⌥-click) and the
/// recording is dropped. Later ones are the user doing something else while talking.
pub const CHORD_WINDOW: f64 = 0.5;

#[derive(Clone, Debug, PartialEq)]
pub struct KeyMachine {
    pub phase: Phase,
}

impl Default for KeyMachine {
    fn default() -> Self {
        Self { phase: Phase::Idle }
    }
}

impl KeyMachine {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn recording(&self) -> Option<&Recording> {
        match &self.phase {
            Phase::Recording(r) => Some(r),
            _ => None,
        }
    }

    /// `now`: seconds on any clock that only goes forward, the same one for every event.
    pub fn handle(&mut self, event: Event, trigger: Trigger, now: f64) -> Action {
        use Action as A;
        use Event as E;
        match (self.phase, event) {
            (Phase::Idle, E::Down { mode }) => {
                self.phase = Phase::Arming {
                    mode,
                    trigger,
                    pressed_at: now,
                };
                A::Arm
            }
            (
                Phase::Arming {
                    mode,
                    trigger: armed,
                    pressed_at,
                },
                E::Armed,
            ) => {
                let latched = armed == Trigger::Toggle;
                self.phase = Phase::Recording(Recording {
                    mode,
                    latched,
                    held: true,
                    pressed_at,
                    live: false,
                });
                A::Start { mode, latched }
            }
            (
                Phase::Arming {
                    mode,
                    trigger: armed,
                    ..
                },
                E::Up { mode: released },
            ) if released == mode => {
                // Released before the microphone opened: a quick tap, which starts a hands-free recording.
                if armed == Trigger::PushToTalk {
                    self.phase = Phase::Idle;
                    return A::Disarm;
                }
                self.phase = Phase::Recording(Recording {
                    mode,
                    latched: true,
                    held: false,
                    pressed_at: now,
                    live: false,
                });
                A::Start {
                    mode,
                    latched: true,
                }
            }
            (Phase::Arming { .. }, E::Chord | E::Cancel { .. } | E::StartFailed) => {
                self.phase = Phase::Idle;
                A::Disarm
            }
            (Phase::Idle | Phase::Arming { .. }, E::Toggle) => {
                self.phase = Phase::Recording(Recording {
                    mode: Mode::Dictate,
                    latched: true,
                    held: false,
                    pressed_at: now,
                    live: false,
                });
                A::Start {
                    mode: Mode::Dictate,
                    latched: true,
                }
            }

            (Phase::Recording(r), E::Down { mode: pressed }) if pressed == r.mode => {
                // Held-to-talk never sees a second press, unless the release went missing: stop then too,
                // rather than leaving only esc.
                self.phase = Phase::Idle;
                A::Stop {
                    missed_release: r.held,
                }
            }
            (Phase::Recording(mut r), E::Up { mode: released }) if released == r.mode && r.held => {
                r.held = false;
                match trigger {
                    Trigger::PushToTalk => {
                        self.phase = Phase::Idle;
                        A::Stop {
                            missed_release: false,
                        }
                    }
                    Trigger::Toggle => {
                        self.phase = Phase::Recording(r);
                        A::None
                    }
                    Trigger::Auto => {
                        if now - r.pressed_at >= HOLD_THRESHOLD {
                            self.phase = Phase::Idle;
                            return A::Stop {
                                missed_release: false,
                            };
                        }
                        r.latched = true; // a tap: keep listening until the next press
                        self.phase = Phase::Recording(r);
                        A::Latch
                    }
                }
            }
            (Phase::Recording(r), E::Chord) if r.held && now - r.pressed_at < CHORD_WINDOW => {
                self.phase = Phase::Idle;
                A::Cancel { silently: true }
            }
            (Phase::Recording(_), E::Toggle | E::Finish) => {
                self.phase = Phase::Idle;
                A::Stop {
                    missed_release: false,
                }
            }
            (Phase::Recording(_), E::Cancel { silently }) => {
                self.phase = Phase::Idle;
                A::Cancel { silently }
            }
            (Phase::Recording(_), E::StartFailed) => {
                self.phase = Phase::Idle;
                A::None
            }
            (Phase::Recording(mut r), E::MicLive) if !r.live => {
                r.live = true;
                self.phase = Phase::Recording(r);
                A::Live
            }
            _ => A::None,
        }
    }
}
