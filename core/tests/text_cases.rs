//! Tests/text-cases.json, the cases the Mac and Windows tests run too, through the same door as the apps.

use cadabra_core::ffi::text_op;
use serde_json::Value;

#[test]
fn every_text_case() {
    let cases: Vec<Value> = serde_json::from_str(include_str!("../../Tests/text-cases.json")).unwrap();
    let mut failures = Vec::new();
    for case in &cases {
        let got = text_op(case).unwrap_or_else(|e| Value::String(format!("error: {e}")));
        if got != case["expect"] {
            failures.push(format!("{} {}: got {got}, expected {}", case["op"], case, case["expect"]));
        }
    }
    assert!(failures.is_empty(), "{} of {} cases failed:\n{}", failures.len(), cases.len(), failures.join("\n"));
}
