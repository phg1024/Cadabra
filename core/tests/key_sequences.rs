//! Every case in Tests/key-sequences.json, the file the Mac and Windows tests used to run on their own copies.

use cadabra_core::keys::{Action, Event, KeyMachine, Mode, Phase, Trigger};
use serde::Deserialize;

#[derive(Deserialize)]
struct Step {
    t: f64,
    event: String,
    action: String,
    phase: String,
}

#[derive(Deserialize)]
struct Case {
    name: String,
    trigger: String,
    steps: Vec<Step>,
}

#[derive(Deserialize)]
struct File {
    cases: Vec<Case>,
}

fn mode(word: Option<&str>) -> Option<Mode> {
    match word {
        None | Some("dictate") => Some(Mode::Dictate),
        Some("rewrite") => Some(Mode::Rewrite),
        Some("agent") => Some(Mode::Agent),
        _ => None,
    }
}

fn event(text: &str) -> Option<Event> {
    let mut words = text.split(' ');
    match words.next() {
        Some("down") => return mode(words.next()).map(|mode| Event::Down { mode }),
        Some("up") => return mode(words.next()).map(|mode| Event::Up { mode }),
        _ => {}
    }
    Some(match text {
        "chord" => Event::Chord,
        "armed" => Event::Armed,
        "toggle" => Event::Toggle,
        "finish" => Event::Finish,
        "cancel" => Event::Cancel { silently: false },
        "cancel silently" => Event::Cancel { silently: true },
        "start failed" => Event::StartFailed,
        "mic live" => Event::MicLive,
        _ => return None,
    })
}

fn name(mode: Mode) -> &'static str {
    match mode {
        Mode::Dictate => "dictate",
        Mode::Rewrite => "rewrite",
        Mode::Agent => "agent",
    }
}

fn describe_action(action: Action) -> String {
    match action {
        Action::None => "none".into(),
        Action::Arm => "arm".into(),
        Action::Disarm => "disarm".into(),
        Action::Start { mode, latched } => format!(
            "start {}{}",
            name(mode),
            if latched { " latched" } else { "" }
        ),
        Action::Stop { missed_release } => if missed_release {
            "stop missed release"
        } else {
            "stop"
        }
        .into(),
        Action::Cancel { silently } => if silently {
            "cancel silently"
        } else {
            "cancel"
        }
        .into(),
        Action::Latch => "latch".into(),
        Action::Live => "live".into(),
    }
}

fn describe_phase(phase: Phase) -> String {
    match phase {
        Phase::Idle => "idle".into(),
        Phase::Arming { mode, .. } => format!("arming {}", name(mode)),
        Phase::Recording(r) => format!(
            "recording {}{}{}{}",
            name(r.mode),
            if r.held { " held" } else { "" },
            if r.latched { " latched" } else { "" },
            if r.live { " live" } else { "" }
        ),
    }
}

#[test]
fn every_shared_key_sequence() {
    let path = concat!(env!("CARGO_MANIFEST_DIR"), "/../Tests/key-sequences.json");
    let file: File = serde_json::from_str(&std::fs::read_to_string(path).unwrap()).unwrap();
    assert!(file.cases.len() >= 20, "the table is there");
    let mut failures = Vec::new();
    for case in &file.cases {
        let trigger: Trigger =
            serde_json::from_value(serde_json::Value::String(case.trigger.clone())).unwrap();
        let mut keys = KeyMachine::new();
        for step in &case.steps {
            let event =
                event(&step.event).unwrap_or_else(|| panic!("unknown event {}", step.event));
            let action = describe_action(keys.handle(event, trigger, step.t));
            let phase = describe_phase(keys.phase);
            if action != step.action || phase != step.phase {
                failures.push(format!(
                    "{}: t={} {}: got {action} / {phase}, want {} / {}",
                    case.name, step.t, step.event, step.action, step.phase
                ));
            }
        }
    }
    assert!(failures.is_empty(), "{}", failures.join("\n"));
}
