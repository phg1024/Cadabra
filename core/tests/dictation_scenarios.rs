//! Every case in Tests/dictation-scenarios.json, through the C interface exactly as the apps call it.

use std::ffi::{CStr, CString};

use cadabra_core::ffi::*;
use serde_json::{Value, json};

fn call(dictations: *mut Dictation, event: &Value, now: f64) -> Value {
    let request = CString::new(json!({ "event": event, "now": now }).to_string()).unwrap();
    unsafe {
        let answer = cadabra_dictations_handle(dictations, request.as_ptr());
        let value = serde_json::from_str(CStr::from_ptr(answer).to_str().unwrap()).unwrap();
        cadabra_free_string(answer);
        value
    }
}

#[test]
fn every_shared_dictation_scenario() {
    let path = concat!(env!("CARGO_MANIFEST_DIR"), "/../Tests/dictation-scenarios.json");
    let file: Value = serde_json::from_str(&std::fs::read_to_string(path).unwrap()).unwrap();
    let cases = file["cases"].as_array().unwrap();
    assert!(cases.len() >= 10, "the table is there");
    let mut failures = Vec::new();
    for case in cases {
        let dictations = cadabra_dictations_new();
        for step in case["steps"].as_array().unwrap() {
            let t = step["t"].as_f64().unwrap();
            let got = call(dictations, &step["event"], t);
            if got != step["expect"] {
                failures.push(format!("{}: t={t} {}: got {got}, want {}", case["name"], step["event"], step["expect"]));
            }
        }
        unsafe { cadabra_dictations_free(dictations) };
    }
    assert!(failures.is_empty(), "\n{}", failures.join("\n"));
}

#[test]
fn bad_dictation_requests_come_back_as_errors() {
    let dictations = cadabra_dictations_new();
    assert!(call(dictations, &json!({"type": "preview", "id": 1}), 0.0)["error"].is_string());
    assert!(call(dictations, &json!({"type": "fly"}), 0.0)["error"].is_string());
    unsafe { cadabra_dictations_free(dictations) };
}
