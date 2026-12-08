//! The C interface as the apps use it: JSON in, JSON out, nothing unwinds.

use std::ffi::{CStr, CString};

use cadabra_core::ffi::*;
use serde_json::{Value, json};

fn call(keys: *mut Keys, request: &str) -> Value {
    let request = CString::new(request).unwrap();
    unsafe {
        let answer = cadabra_keys_handle(keys, request.as_ptr());
        let value = serde_json::from_str(CStr::from_ptr(answer).to_str().unwrap()).unwrap();
        cadabra_free_string(answer);
        value
    }
}

#[test]
fn a_held_dictation_through_the_c_interface() {
    let keys = cadabra_keys_new();
    let down = call(
        keys,
        r#"{"event":{"type":"down","mode":"dictate"},"trigger":"auto","now":0}"#,
    );
    assert_eq!(down["action"], json!({"type": "arm"}));
    assert_eq!(down["phase"]["type"], "arming");
    let armed = call(
        keys,
        r#"{"event":{"type":"armed"},"trigger":"auto","now":0.12}"#,
    );
    assert_eq!(
        armed["action"],
        json!({"type": "start", "mode": "dictate", "latched": false})
    );
    assert_eq!(
        armed["phase"],
        json!({"type": "recording", "mode": "dictate", "latched": false, "held": true, "pressedAt": 0.0, "live": false})
    );
    let up = call(
        keys,
        r#"{"event":{"type":"up","mode":"dictate"},"trigger":"auto","now":2}"#,
    );
    assert_eq!(
        up["action"],
        json!({"type": "stop", "missedRelease": false})
    );
    assert_eq!(up["phase"], json!({"type": "idle"}));
    unsafe { cadabra_keys_free(keys) };
}

#[test]
fn bad_requests_come_back_as_errors() {
    let keys = cadabra_keys_new();
    assert!(
        call(keys, "not json")["error"]
            .as_str()
            .unwrap()
            .starts_with("bad request")
    );
    assert!(
        call(
            keys,
            r#"{"event":{"type":"jump"},"trigger":"auto","now":0}"#
        )["error"]
            .is_string()
    );
    unsafe {
        let answer = cadabra_keys_handle(std::ptr::null_mut(), c"{}".as_ptr());
        assert!(
            CStr::from_ptr(answer)
                .to_str()
                .unwrap()
                .contains("null handle")
        );
        cadabra_free_string(answer);
        cadabra_keys_free(keys);
        cadabra_free_string(std::ptr::null_mut());
    }
    let version = unsafe { CStr::from_ptr(cadabra_core_version()) }
        .to_str()
        .unwrap();
    assert_eq!(version, cadabra_core::VERSION);
}
