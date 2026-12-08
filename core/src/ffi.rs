//! The C interface both apps call. Each state machine is an opaque handle; an event goes in as a JSON string
//! and the answer comes back as one, which the caller gives back to `cadabra_free_string`. JSON keeps the
//! boundary free of struct layouts that Rust, Swift and C# would each have to get right.
//!
//! Nothing here may unwind into the caller: a panic becomes `{"error": "..."}`.

use std::ffi::{CStr, CString, c_char};
use std::panic::{AssertUnwindSafe, catch_unwind};

use serde::Deserialize;
use serde_json::{Value, json};

use crate::dictation::{self, Dictations};
use crate::keys::{Event, KeyMachine, Trigger};

fn reply(value: Value) -> *mut c_char {
    // serde_json never puts a NUL in its output (it escapes U+0000), so this can't fail.
    CString::new(value.to_string())
        .map(CString::into_raw)
        .unwrap_or(std::ptr::null_mut())
}

fn error(message: impl Into<String>) -> *mut c_char {
    reply(json!({ "error": message.into() }))
}

/// Runs `body` on the request text; malformed input, a null pointer or a panic come back as `{"error": ...}`.
fn guarded(
    request: *const c_char,
    body: impl FnOnce(&str) -> Result<Value, String>,
) -> *mut c_char {
    if request.is_null() {
        return error("null request");
    }
    // SAFETY: the caller passes a NUL-terminated string that stays valid for this call.
    let text = match unsafe { CStr::from_ptr(request) }.to_str() {
        Ok(text) => text,
        Err(_) => return error("request is not UTF-8"),
    };
    match catch_unwind(AssertUnwindSafe(|| body(text))) {
        Ok(Ok(value)) => reply(value),
        Ok(Err(message)) => error(message),
        Err(_) => error("internal error"),
    }
}

/// The core's version, for the logs. Static: don't free it.
#[unsafe(no_mangle)]
pub extern "C" fn cadabra_core_version() -> *const c_char {
    static VERSION: &[u8] = concat!(env!("CARGO_PKG_VERSION"), "\0").as_bytes();
    VERSION.as_ptr().cast()
}

/// Frees a string this library returned. Null is fine.
///
/// # Safety
/// `s` must come from this library and not have been freed already.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cadabra_free_string(s: *mut c_char) {
    if !s.is_null() {
        // SAFETY: made by CString::into_raw in `reply`, freed once.
        drop(unsafe { CString::from_raw(s) });
    }
}

// MARK: - The dictation keys

pub struct Keys(KeyMachine);

#[unsafe(no_mangle)]
pub extern "C" fn cadabra_keys_new() -> *mut Keys {
    Box::into_raw(Box::new(Keys(KeyMachine::new())))
}

/// # Safety
/// `keys` must come from `cadabra_keys_new` and not have been freed already. Null is fine.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cadabra_keys_free(keys: *mut Keys) {
    if !keys.is_null() {
        // SAFETY: made by Box::into_raw in `cadabra_keys_new`, freed once.
        drop(unsafe { Box::from_raw(keys) });
    }
}

#[derive(Deserialize)]
struct KeysRequest {
    event: Event,
    trigger: Trigger,
    /// Seconds on a clock that only goes forward.
    now: f64,
}

/// Handles one event: `{"event": {"type": "down", "mode": "dictate"}, "trigger": "auto", "now": 12.5}`.
/// Answers `{"action": {"type": "start", "mode": "dictate", "latched": false}, "phase": {"type": "recording", ...}}`.
///
/// # Safety
/// `keys` must come from `cadabra_keys_new`; `request` must be a NUL-terminated string. The answer goes back to
/// `cadabra_free_string`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cadabra_keys_handle(
    keys: *mut Keys,
    request: *const c_char,
) -> *mut c_char {
    if keys.is_null() {
        return error("null handle");
    }
    // SAFETY: a live handle from `cadabra_keys_new`; the apps call it from one thread at a time.
    let keys = unsafe { &mut *keys };
    guarded(request, |text| {
        let request: KeysRequest =
            serde_json::from_str(text).map_err(|e| format!("bad request: {e}"))?;
        let action = keys.0.handle(request.event, request.trigger, request.now);
        Ok(json!({ "action": action, "phase": keys.0.phase }))
    })
}

// MARK: - A dictation's life

pub struct Dictation(Dictations);

#[unsafe(no_mangle)]
pub extern "C" fn cadabra_dictations_new() -> *mut Dictation {
    Box::into_raw(Box::new(Dictation(Dictations::new())))
}

/// # Safety
/// `dictations` must come from `cadabra_dictations_new` and not have been freed already. Null is fine.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cadabra_dictations_free(dictations: *mut Dictation) {
    if !dictations.is_null() {
        // SAFETY: made by Box::into_raw in `cadabra_dictations_new`, freed once.
        drop(unsafe { Box::from_raw(dictations) });
    }
}

#[derive(Deserialize)]
struct DictationRequest {
    event: dictation::Event,
    now: f64,
}

/// Handles one event: `{"event": {"type": "preview", "id": 1, "text": "...", "field": {"focus": "same",
/// "before": "...", "selected": false}}, "now": 3.2}`. Answers the action, e.g.
/// `{"type": "edit", "backspaces": 2, "insert": "...", "last": false}`.
///
/// # Safety
/// `dictations` must come from `cadabra_dictations_new`; `request` must be a NUL-terminated string. The answer
/// goes back to `cadabra_free_string`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cadabra_dictations_handle(dictations: *mut Dictation, request: *const c_char) -> *mut c_char {
    if dictations.is_null() {
        return error("null handle");
    }
    // SAFETY: a live handle from `cadabra_dictations_new`; the apps call it from one thread at a time.
    let dictations = unsafe { &mut *dictations };
    guarded(request, |text| {
        let request: DictationRequest = serde_json::from_str(text).map_err(|e| format!("bad request: {e}"))?;
        serde_json::to_value(dictations.0.handle(request.event, request.now)).map_err(|e| e.to_string())
    })
}

// MARK: - Text

/// One piece of text logic, no state: `{"op": "fixes", "typed": "...", "edited": "..."}` answers
/// `{"result": [["heard", "meant"]]}`. The ops are in `text_op`; the cases in Tests/text-cases.json.
///
/// # Safety
/// `request` must be a NUL-terminated string. The answer goes back to `cadabra_free_string`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cadabra_text(request: *const c_char) -> *mut c_char {
    guarded(request, |text| {
        let request: Value = serde_json::from_str(text).map_err(|e| format!("bad request: {e}"))?;
        Ok(json!({ "result": text_op(&request)? }))
    })
}

/// Answers one text request; the Rust tests call it too, so the case file goes through the same door.
pub fn text_op(request: &Value) -> Result<Value, String> {
    use crate::{corrector, learned, text};
    let s = |key: &str| request.get(key).and_then(Value::as_str).ok_or_else(|| format!("missing \"{key}\""));
    // Optional text: empty when left out.
    let o = |key: &str| request.get(key).and_then(Value::as_str).unwrap_or("");
    let prompt = |(system, user): (String, String)| json!({ "system": system, "user": user });
    let op = s("op")?;
    let fixes = || -> Result<Vec<learned::Fix>, String> {
        serde_json::from_value(request.get("fixes").cloned().unwrap_or_else(|| json!([]))).map_err(|e| format!("\"fixes\": {e}"))
    };
    Ok(match op {
        "phoneticKey" => json!(text::phonetic_key(s("text")?)),
        "soundsAlike" => json!(text::sounds_alike(s("a")?, s("b")?)),
        "isEnglishWord" => json!(text::is_english_word(s("text")?)),
        "isSpelledRight" => json!(text::is_spelled_right(s("word")?)),
        "tokens" => json!(text::tokens(s("text")?)),
        "diff" => {
            let list = |key: &str| -> Result<Vec<String>, String> {
                serde_json::from_value(request.get(key).cloned().unwrap_or_default()).map_err(|e| format!("\"{key}\": {e}"))
            };
            json!(text::diff(&list("a")?, &list("b")?))
        }
        "fixes" => json!(text::fixes(s("typed")?, s("edited")?)),
        "pieces" => json!(text::pieces(s("original")?, s("edited")?)),
        "substitutions" => json!(text::substitutions(s("typed")?, s("edited")?)),
        "containsTerm" => json!(text::contains_term(s("text")?, s("term")?)),
        "repeatedEnding" => json!(text::repeated_ending(s("text")?)),
        "join" => json!(text::join(s("a")?, s("b")?)),
        "around" => {
            let caret = request.get("caret").and_then(Value::as_i64).ok_or("missing \"caret\"")?;
            let (before, after) = text::around(s("text")?, caret);
            json!({ "before": before, "after": after })
        }
        "without" => match text::without(s("before")?, s("after")?, s("typed")?) {
            Some((before, after)) => json!({ "before": before, "after": after }),
            None => Value::Null,
        },
        "contextWords" => {
            let limit = request.get("limit").and_then(Value::as_u64).unwrap_or(20) as usize;
            json!(text::context_words(s("before")?, s("after")?, limit))
        }
        "hotwordUsable" => json!(text::hotword_usable(s("word")?)),
        // Learned fixes: the app passes its list ("fixes": [{"id", "heard", "meant", "count", "lastSeen"}]).
        "learn" => {
            let weight = request.get("weight").and_then(Value::as_u64).unwrap_or(1) as u32;
            let now = request.get("now").and_then(Value::as_f64).ok_or("missing \"now\"")?;
            let (fixes, pairs) = learned::learn(&fixes()?, s("typed")?, s("edited")?, weight, now);
            json!({ "fixes": fixes, "pairs": pairs })
        }
        "soundingAlike" => json!(learned::sounding_alike(&fixes()?)),
        "applyFixes" => json!(learned::apply(&fixes()?, s("text")?)),
        "hints" => {
            let limit = request.get("limit").and_then(Value::as_u64).unwrap_or(20) as usize;
            let (sure, once) = learned::hints(&fixes()?, s("text")?, limit);
            json!({ "sure": sure, "once": once })
        }
        "learnedHotwords" => json!(learned::hotwords(&fixes()?)),
        "learnedTerms" => json!(learned::terms(&fixes()?)),
        "keep" => json!(learned::keep(&fixes()?, s("vocabulary")?)),
        "vocabularyTerms" => json!(learned::vocabulary_terms(s("vocabulary")?)),
        "fixCore" => json!(learned::core(s("heard")?, s("meant")?)),
        "describeFixes" => json!(fixes()?.iter().map(|f| json!({
            "core": f.core(), "confirmed": f.confirmed(), "applies": f.applies(), "soundsAlike": f.sounds_alike()
        })).collect::<Vec<_>>()),
        "correctPrompt" => prompt(corrector::correct_prompt(s("text")?, o("vocabulary"), o("sure"), o("once"), o("before"), o("after"))),
        "translatePrompt" => prompt(corrector::translate_prompt(s("text")?, o("vocabulary"), o("sure"), o("before"), o("after"))),
        "rewritePrompt" => prompt(corrector::rewrite_prompt(o("selection"), s("instruction")?, o("before"), o("after"))),
        "qwenFourPrompt" => json!(corrector::qwen_four_prompt(s("system")?, s("user")?)),
        "chatmlPrompt" => json!(corrector::chatml_prompt(s("system")?, s("user")?)),
        "answer" => {
            let keep: Vec<String> = serde_json::from_value(request.get("keep").cloned().unwrap_or_else(|| json!([])))
                .map_err(|e| format!("\"keep\": {e}"))?;
            json!(corrector::answer(s("output")?, s("text")?, &keep))
        }
        "translation" => json!(corrector::translation(s("output")?)),
        "cleanRewrite" => json!(corrector::clean_rewrite(s("output")?)),
        "vet" => json!(corrector::vet(s("original")?, s("corrected")?)),
        "respace" => json!(corrector::respace(s("text")?, s("original")?)),
        "dropsWords" => json!(corrector::drops_words(s("original")?, s("corrected")?, s("text")?)),
        _ => return Err(format!("unknown op \"{op}\"")),
    })
}
