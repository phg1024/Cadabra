//! Fixes learned from the user's own corrections: when one is learned, which apply by themselves, and what the
//! correction model and the speech decoder are told. The apps keep the list in their own file (with an id per
//! fix) and pass it in; what changes comes back.

use std::collections::HashSet;

use serde::{Deserialize, Serialize};

use crate::text;

/// Times a fix must be made before it applies by itself. A fix made in History counts as two.
pub const CONFIRM_AT: u32 = 2;
/// The most fixes kept; the ones not seen for longest go first.
pub const LIMIT: usize = 1000;

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Fix {
    /// The app's id for it; null for one learned just now.
    #[serde(default)]
    pub id: Option<String>,
    pub heard: String,
    pub meant: String,
    pub count: u32,
    /// Seconds since 1970.
    pub last_seen: f64,
}

impl Fix {
    pub fn confirmed(&self) -> bool {
        self.count >= CONFIRM_AT
    }

    /// The two sides without the neighbours kept for context: 有铺 → 有push is 铺 → push.
    pub fn core(&self) -> (String, String) {
        core(&self.heard, &self.meant)
    }

    /// Applied to new dictations without asking the language model: confirmed, and not a plain English word on
    /// the heard side ("evaluate" → "evaluator" would rewrite every "evaluate").
    pub fn applies(&self) -> bool {
        self.confirmed() && !text::is_english_word(&self.core().0)
    }

    /// A mishearing rather than the user rewriting what they said: the two sides sound alike.
    pub fn sounds_alike(&self) -> bool {
        let (heard, meant) = self.core();
        text::sounds_alike(&heard, &meant)
    }
}

/// The two sides without the tokens they share at either end (one is always kept).
pub fn core(heard: &str, meant: &str) -> (String, String) {
    let (h, m) = (text::tokens(heard), text::tokens(meant));
    let (mut hs, mut he, mut ms, mut me) = (0, h.len(), 0, m.len());
    while he - hs > 1 && me - ms > 1 && h[hs] == m[ms] {
        hs += 1;
        ms += 1;
    }
    while he - hs > 1 && me - ms > 1 && h[he - 1] == m[me - 1] {
        he -= 1;
        me -= 1;
    }
    (text::trim_blanks(&h[hs..he].concat()).to_string(), text::trim_blanks(&m[ms..me].concat()).to_string())
}

/// Learns from the user turning `typed` into `edited`: the list afterwards, and the (heard, meant) pairs
/// recorded. Only what sounds like what was typed: changing the wording is not a mishearing to learn.
pub fn learn(fixes: &[Fix], typed: &str, edited: &str, weight: u32, now: f64) -> (Vec<Fix>, Vec<(String, String)>) {
    let pairs: Vec<(String, String)> = text::fixes(typed, edited)
        .into_iter()
        .filter(|(heard, meant)| {
            let (h, m) = core(heard, meant);
            text::sounds_alike(&h, &m)
        })
        .collect();
    let mut list = fixes.to_vec();
    for (heard, meant) in &pairs {
        if let Some(fix) = list.iter_mut().find(|f| &f.heard == heard && &f.meant == meant) {
            fix.count += weight;
            fix.last_seen = now;
        } else {
            list.push(Fix { id: None, heard: heard.clone(), meant: meant.clone(), count: weight, last_seen: now });
        }
        // The user changed their mind: an older fix of the same words the other way round goes.
        list.retain(|f| !(&f.heard == meant && &f.meant == heard));
    }
    if list.len() > LIMIT {
        list.sort_by(|a, b| b.last_seen.total_cmp(&a.last_seen));
        list.truncate(LIMIT);
    }
    (list, pairs)
}

/// The fixes that sound alike: older ones may be rewrites taken for mishearings.
pub fn sounding_alike(fixes: &[Fix]) -> Vec<Fix> {
    fixes.iter().filter(|f| f.sounds_alike()).cloned().collect()
}

/// Applies the fixes that apply by themselves, longest first.
pub fn apply(fixes: &[Fix], text: &str) -> String {
    let mut applying: Vec<&Fix> = fixes.iter().filter(|f| f.applies()).collect();
    applying.sort_by_key(|f| std::cmp::Reverse(text::length(&f.heard)));
    let mut out = text.to_string();
    for fix in applying {
        out = if fix.heard.is_ascii() {
            // English: whole words only, any case ("Deline" as well as "deline").
            replace_word(&out, &fix.heard, &fix.meant)
        } else {
            out.replace(&fix.heard, &fix.meant)
        };
    }
    out
}

/// Every whole-word, any-case `word` (ASCII) in `text` replaced by `with`.
fn replace_word(text: &str, word: &str, with: &str) -> String {
    if word.is_empty() {
        return text.to_string();
    }
    let lower = text.to_ascii_lowercase();
    let (hay, needle) = (lower.as_bytes(), word.to_ascii_lowercase());
    let needle = needle.as_bytes();
    let alnum = |at: Option<usize>| at.and_then(|i| hay.get(i)).is_some_and(u8::is_ascii_alphanumeric);
    let mut out = String::with_capacity(text.len());
    let (mut i, mut copied) = (0, 0);
    while i + needle.len() <= hay.len() {
        if &hay[i..i + needle.len()] == needle && !alnum(i.checked_sub(1)) && !alnum(Some(i + needle.len())) {
            out.push_str(&text[copied..i]);
            out.push_str(with);
            i += needle.len();
            copied = i;
        } else {
            i += 1;
        }
    }
    out.push_str(&text[copied..]);
    out
}

/// For the correction model's prompt, "heard → meant；...": `sure` the confirmed fixes, to follow; `once` those
/// made once, often right only for that sentence (模型 → 波形 once, about a waveform), only a lead. The fixes
/// that may matter for this text come first, then the most made, then the latest.
pub fn hints(fixes: &[Fix], text: &str, limit: usize) -> (String, String) {
    let lower = text.to_lowercase();
    let mut relevant: Vec<&Fix> = fixes.iter().collect();
    relevant.sort_by(|a, b| {
        let (ina, inb) = (lower.contains(&a.heard.to_lowercase()), lower.contains(&b.heard.to_lowercase()));
        inb.cmp(&ina).then(b.count.cmp(&a.count)).then(b.last_seen.total_cmp(&a.last_seen))
    });
    relevant.truncate(limit);
    let list = |sure: bool| {
        relevant.iter().filter(|f| f.confirmed() == sure).map(|f| format!("{} → {}", f.heard, f.meant)).collect::<Vec<_>>().join("；")
    };
    (list(true), list(false))
}

/// English words the user corrected to (push, commit), for the speech decoder to favour. Learned Chinese
/// words stay out: they are mostly everyday ones (这边), and favouring them changes others.
pub fn hotwords(fixes: &[Fix]) -> Vec<String> {
    let mut seen = HashSet::new();
    let mut out = Vec::new();
    for fix in fixes {
        for word in english_words(&fix.core().1) {
            if seen.insert(word.to_lowercase()) {
                out.push(word);
            }
        }
    }
    out
}

/// The words the word memory remembers (core/src/memory.rs): what each fix corrected to, without the neighbours
/// kept for context, where it is long enough to find by its sound; each once, in the fixes' order.
pub fn memory_words(fixes: &[Fix]) -> Vec<String> {
    let mut seen = HashSet::new();
    let mut out = Vec::new();
    for fix in fixes {
        let (_, meant) = fix.core();
        let meant = meant.trim().to_string();
        if text::hotword_usable(&meant) && seen.insert(meant.to_lowercase()) {
            out.push(meant);
        }
    }
    out
}

/// `[A-Za-z][A-Za-z0-9-]+`, left to right.
fn english_words(s: &str) -> Vec<String> {
    let b = s.as_bytes();
    let tail = |c: u8| c.is_ascii_alphanumeric() || c == b'-';
    let mut out = Vec::new();
    let mut i = 0;
    while i < b.len() {
        if !b[i].is_ascii_alphabetic() {
            i += 1;
            continue;
        }
        let mut end = i + 1;
        while end < b.len() && tail(b[end]) {
            end += 1;
        }
        if end - i >= 2 {
            out.push(s[i..end].to_string());
        }
        i = end;
    }
    out
}

/// A word the user has corrected to, with every way it was misheard.
struct Term {
    word: String,
    count: u32,
    last_seen: f64,
    /// The heard sides of its fixes, in lower case.
    heard: Vec<String>,
    /// The count of the fix its spelling comes from.
    spelled_by: u32,
}

/// The words the user has corrected to, each once however many ways it was misheard (A站, A证 → Agent), most
/// corrected first, then the latest. A single Chinese character says nothing on its own (液) and is left out.
fn ranked(fixes: &[Fix]) -> Vec<Term> {
    let mut terms: Vec<Term> = Vec::new();
    for fix in fixes {
        let meant = text::trim_blanks(&fix.core().1).to_string();
        if meant.is_empty() || (meant.chars().count() == 1 && !meant.is_ascii()) {
            continue;
        }
        // With the neighbour kept for context: 站 alone is in too many sentences, A站 isn't.
        let heard = fix.heard.to_lowercase();
        match terms.iter_mut().find(|t| t.word.to_lowercase() == meant.to_lowercase()) {
            Some(term) => {
                term.count += fix.count;
                term.last_seen = term.last_seen.max(fix.last_seen);
                if !term.heard.contains(&heard) {
                    term.heard.push(heard);
                }
                if fix.count > term.spelled_by {
                    (term.word, term.spelled_by) = (meant, fix.count);
                }
            }
            None => terms.push(Term { word: meant, count: fix.count, last_seen: fix.last_seen, heard: vec![heard], spelled_by: fix.count }),
        }
    }
    terms.sort_by(|a, b| b.count.cmp(&a.count).then(b.last_seen.total_cmp(&a.last_seen)));
    terms
}

/// Words the user has corrected to: most corrected first, then the latest.
pub fn terms(fixes: &[Fix]) -> Vec<String> {
    ranked(fixes).into_iter().map(|t| t.word).collect()
}

/// About how much of the prompt the learned words may take: characters of the list. Every one is read with every
/// dictation, and a longer list measured no better (2026-12: 38 words vs 83), only slower.
pub const VOCABULARY_BUDGET: usize = 250;

/// The vocabulary the correction model is given for `text`: the user's own, then the words they corrected to
/// while the list is under `budget` characters (most corrected first, so the list stays the same from one
/// dictation to the next), then any further word whose misheard form is in `text`, however far down it is.
pub fn vocabulary(user: &str, fixes: &[Fix], text: &str, budget: usize) -> String {
    let mut out = vocabulary_terms(user);
    let mut seen: HashSet<String> = out.iter().map(|w| w.to_lowercase()).collect();
    let mut length: usize = out.iter().map(|w| w.chars().count() + 2).sum();
    let lower = text.to_lowercase();
    let mut later = Vec::new();
    for term in ranked(fixes) {
        if seen.contains(&term.word.to_lowercase()) {
            continue;
        }
        if length + term.word.chars().count() + 2 <= budget {
            length += term.word.chars().count() + 2;
            seen.insert(term.word.to_lowercase());
            out.push(term.word);
        } else if term.heard.iter().any(|h| !h.is_empty() && lower.contains(h.as_str())) {
            seen.insert(term.word.to_lowercase());
            later.push(term.word);
        }
    }
    out.extend(later);
    out.join(", ")
}

/// The user's vocabulary setting as a list: commas, 、, semicolons or new lines (\n or \r\n) between the terms.
pub fn vocabulary_terms(vocabulary: &str) -> Vec<String> {
    vocabulary
        .split(|c: char| ",，、;；\r\n".contains(c))
        .map(|t| text::trim_blanks(t).to_string())
        .filter(|t| !t.is_empty())
        .collect()
}

/// Words the corrector must leave where they are: the user's vocabulary and what they corrected to, except
/// what a fix of theirs says to change.
pub fn keep(fixes: &[Fix], vocabulary: &str) -> Vec<String> {
    let changed: HashSet<String> = fixes.iter().map(|f| f.core().0.to_lowercase()).collect();
    let mut seen = HashSet::new();
    vocabulary_terms(vocabulary)
        .into_iter()
        .chain(terms(fixes))
        .filter(|w| !changed.contains(&w.to_lowercase()) && seen.insert(w.to_lowercase()))
        .collect()
}
