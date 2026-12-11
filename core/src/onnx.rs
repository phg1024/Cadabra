//! A model file with one more output: an inner tensor of the graph made an output of the whole model, so
//! onnxruntime hands it back next to the usual ones. The word memory needs SenseVoice's encoder output, which
//! the exported model keeps inside.
//!
//! The model is a protobuf ModelProto; only the top level is walked: field 7 is the graph (a GraphProto), and
//! a graph's outputs are its repeated field 12 (ValueInfoProto). A new output goes at the end of the graph,
//! which protobuf reads the same as anywhere else among its fields.

/// `model` with `name` (a tensor of floats inside the graph) added to its outputs. None if `model` isn't a
/// ModelProto with a graph, or the graph already outputs `name`.
pub fn with_output(model: &[u8], name: &str) -> Option<Vec<u8>> {
    let mut out = Vec::with_capacity(model.len() + name.len() + 32);
    let mut at = 0;
    let mut done = false;
    while at < model.len() {
        let start = at;
        let key = varint(model, &mut at)?;
        let (field, wire) = (key >> 3, key & 7);
        match wire {
            0 => {
                varint(model, &mut at)?;
            }
            1 => at = at.checked_add(8)?,
            5 => at = at.checked_add(4)?,
            2 => {
                let len = usize::try_from(varint(model, &mut at)?).ok()?;
                let body = at;
                at = at.checked_add(len)?;
                if at > model.len() {
                    return None;
                }
                if field == 7 && !done {
                    let graph = &model[body..at];
                    if outputs(graph)?.iter().any(|o| o == name) {
                        return None;
                    }
                    let mut grown = graph.to_vec();
                    grown.extend(field_bytes(12, &value_info(name)));
                    out.extend(field_bytes(7, &grown));
                    done = true;
                    continue;
                }
            }
            _ => return None,
        }
        if at > model.len() {
            return None;
        }
        out.extend_from_slice(&model[start..at]);
    }
    done.then_some(out)
}

/// The names of a graph's outputs.
fn outputs(graph: &[u8]) -> Option<Vec<String>> {
    let mut names = Vec::new();
    let mut at = 0;
    while at < graph.len() {
        let key = varint(graph, &mut at)?;
        match key & 7 {
            0 => {
                varint(graph, &mut at)?;
            }
            1 => at += 8,
            5 => at += 4,
            2 => {
                let len = usize::try_from(varint(graph, &mut at)?).ok()?;
                let body = graph.get(at..at.checked_add(len)?)?;
                at += len;
                if key >> 3 == 12 {
                    names.push(value_info_name(body)?);
                }
            }
            _ => return None,
        }
    }
    Some(names)
}

fn value_info_name(info: &[u8]) -> Option<String> {
    let mut at = 0;
    while at < info.len() {
        let key = varint(info, &mut at)?;
        match key & 7 {
            0 => {
                varint(info, &mut at)?;
            }
            1 => at += 8,
            5 => at += 4,
            2 => {
                let len = usize::try_from(varint(info, &mut at)?).ok()?;
                let body = info.get(at..at.checked_add(len)?)?;
                at += len;
                if key >> 3 == 1 {
                    return String::from_utf8(body.to_vec()).ok();
                }
            }
            _ => return None,
        }
    }
    Some(String::new())
}

/// ValueInfoProto { name = 1; type = 2: TypeProto { tensor_type = 1: { elem_type = 1: FLOAT (1) } } }.
fn value_info(name: &str) -> Vec<u8> {
    let tensor = [0x08, 0x01]; // elem_type = FLOAT
    let ty = field_bytes(1, &tensor);
    let mut info = field_bytes(1, name.as_bytes());
    info.extend(field_bytes(2, &ty));
    info
}

fn field_bytes(field: u64, body: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(body.len() + 12);
    put_varint(&mut out, (field << 3) | 2);
    put_varint(&mut out, body.len() as u64);
    out.extend_from_slice(body);
    out
}

fn varint(bytes: &[u8], at: &mut usize) -> Option<u64> {
    let mut value = 0u64;
    for shift in (0..64).step_by(7) {
        let byte = *bytes.get(*at)?;
        *at += 1;
        value |= u64::from(byte & 0x7f) << shift;
        if byte & 0x80 == 0 {
            return Some(value);
        }
    }
    None
}

fn put_varint(out: &mut Vec<u8>, mut value: u64) {
    while value >= 0x80 {
        out.push((value as u8) | 0x80);
        value >>= 7;
    }
    out.push(value as u8);
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A ModelProto with an ir_version, a graph with one output "logits" and a node-ish field, and an opset.
    fn model() -> Vec<u8> {
        let mut graph = field_bytes(1, b"node bytes");
        graph.extend(field_bytes(12, &value_info("logits")));
        let mut m = vec![0x08, 0x07]; // ir_version = 7
        m.extend(field_bytes(7, &graph));
        m.extend(field_bytes(8, &[0x10, 0x11])); // opset_import
        m
    }

    #[test]
    fn adds_the_output_at_the_end_of_the_graph() {
        let grown = with_output(&model(), "/encoder/out").unwrap();
        let mut at = 0;
        let mut graph = None;
        while at < grown.len() {
            let key = varint(&grown, &mut at).unwrap();
            if key & 7 == 0 {
                varint(&grown, &mut at).unwrap();
                continue;
            }
            let len = varint(&grown, &mut at).unwrap() as usize;
            if key >> 3 == 7 {
                graph = Some(grown[at..at + len].to_vec());
            }
            at += len;
        }
        assert_eq!(outputs(&graph.unwrap()).unwrap(), vec!["logits", "/encoder/out"]);
        // Everything else is as it was.
        assert!(grown.starts_with(&[0x08, 0x07]));
        assert!(grown.ends_with(&field_bytes(8, &[0x10, 0x11])));
    }

    #[test]
    fn not_twice_and_not_without_a_graph() {
        let once = with_output(&model(), "x").unwrap();
        assert_eq!(with_output(&once, "x"), None);
        assert_eq!(with_output(&model(), "logits"), None);
        assert_eq!(with_output(&[0x08, 0x07], "x"), None);
        assert_eq!(with_output(&[0xff, 0xff], "x"), None);
    }

    #[test]
    fn long_lengths_take_several_bytes() {
        let mut out = Vec::new();
        put_varint(&mut out, 300);
        assert_eq!(out, [0xac, 0x02]);
        let mut at = 0;
        assert_eq!(varint(&out, &mut at), Some(300));
    }
}
