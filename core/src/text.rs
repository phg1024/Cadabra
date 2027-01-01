//! Text logic both apps share: how text sounds (`phonetic`), what changed between two texts (`diff`), a
//! word the recognizer wrote with its ending twice (`repeated_ending`), and the text around the cursor
//! (`context`). Characters are user-perceived characters (grapheme clusters), as Swift counts them.

use std::collections::{HashMap, HashSet};
use std::io::Read;
use std::sync::OnceLock;

use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;
use unicode_segmentation::UnicodeSegmentation;

// MARK: - Characters

/// The user-perceived characters of `s`.
pub fn chars(s: &str) -> Vec<&str> {
    s.graphemes(true).collect()
}

pub fn length(s: &str) -> usize {
    s.graphemes(true).count()
}

fn first(ch: &str) -> Option<char> {
    ch.chars().next()
}

/// A letter: its first scalar is Alphabetic (Swift's `isLetter`).
pub fn is_letter(ch: &str) -> bool {
    first(ch).is_some_and(char::is_alphabetic)
}

/// A number: digits, other numerals, and Han numerals such as 四 and 万 (Swift's `isNumber`).
pub fn is_number(ch: &str) -> bool {
    const HAN_NUMERALS: &str = "〇零一二三四五六七八九十百千万萬亿億兆两兩壹贰貳叁參肆伍陆陸柒捌玖拾佰仟廿卅卌";
    first(ch).is_some_and(|c| c.is_numeric() || HAN_NUMERALS.contains(c))
}

pub fn is_whitespace(ch: &str) -> bool {
    first(ch).is_some_and(char::is_whitespace)
}

pub fn is_punctuation(ch: &str) -> bool {
    first(ch).is_some_and(|c| {
        matches!(
            get_general_category(c),
            GeneralCategory::ConnectorPunctuation
                | GeneralCategory::DashPunctuation
                | GeneralCategory::OpenPunctuation
                | GeneralCategory::ClosePunctuation
                | GeneralCategory::InitialPunctuation
                | GeneralCategory::FinalPunctuation
                | GeneralCategory::OtherPunctuation
        )
    })
}

fn is_ascii(ch: &str) -> bool {
    ch.len() == 1 && ch.as_bytes()[0] < 128
}

/// A CJK ideograph (Unicode's Ideographic property).
pub fn is_ideographic(c: char) -> bool {
    matches!(c as u32,
        0x4E00..=0x9FFF | 0x3400..=0x4DBF | 0xF900..=0xFAFF | 0x20000..=0x323AF | 0x3006 | 0x3007
        | 0x3021..=0x3029 | 0x3038..=0x303A | 0x17000..=0x18CFF | 0x1B170..=0x1B2FF)
}

pub fn has_han(s: &str) -> bool {
    s.chars().any(is_ideographic)
}

/// Trims spaces and tabs, not line breaks (Swift's `.whitespaces`).
pub fn trim_blanks(s: &str) -> &str {
    s.trim_matches(|c: char| c.is_whitespace() && !matches!(c, '\n' | '\r' | '\u{0B}' | '\u{0C}' | '\u{85}' | '\u{2028}' | '\u{2029}'))
}

// MARK: - How text sounds

/// Roughly how text sounds, to tell a mishearing (不许 → push, 派森 → Python) from a rewrite (电脑 → 手机,
/// engine → model). Chinese goes through pinyin (one reading per character, from macOS's Han-Latin
/// transform); then letters that are easily heard as one another fall together, and a run of vowels counts
/// as one.
pub fn phonetic_key(text: &str) -> String {
    let table = pinyin();
    let mut spelled = String::with_capacity(text.len() * 3);
    for c in text.chars() {
        match table.get(&c) {
            Some(p) => {
                spelled.push(' ');
                spelled.push_str(p);
                spelled.push(' ');
            }
            None => spelled.push(c),
        }
    }
    let plain: String = spelled
        .nfd()
        .filter(|c| get_general_category(*c) != GeneralCategory::NonspacingMark)
        .collect::<String>()
        .to_lowercase();
    // English -er sounds like a plain vowel to most ears here (ender ~ 恩的).
    let mut s: String = er_as_vowel(&plain).chars().filter(char::is_ascii_alphabetic).collect();
    for (from, to) in [("sh", "s"), ("ch", "s"), ("zh", "s"), ("ph", "f"), ("th", "t"), ("ck", "k"), ("ng", "n")] {
        s = s.replace(from, to);
    }
    let mut out = String::with_capacity(s.len());
    for c in s.chars() {
        let mapped = match c {
            'b' | 'p' => 'p',
            'd' | 't' => 't',
            'g' | 'k' | 'c' => 'k',
            'q' | 's' | 'z' | 'x' | 'j' => 's',
            'l' | 'n' | 'r' | 'm' => 'n',
            'f' | 'h' | 'w' | 'v' => 'f',
            _ => 'a', // vowels and y
        };
        if !out.ends_with(mapped) {
            out.push(mapped);
        }
    }
    out
}

/// "er" at the end of a word becomes "a".
fn er_as_vowel(s: &str) -> String {
    let cs: Vec<char> = s.chars().collect();
    let word = |c: char| c.is_alphanumeric() || c == '_';
    let mut out = String::with_capacity(s.len());
    let mut i = 0;
    while i < cs.len() {
        if cs[i] == 'e' && i + 1 < cs.len() && cs[i + 1] == 'r' && (i + 2 == cs.len() || !word(cs[i + 2])) {
            out.push('a');
            i += 2;
        } else {
            out.push(cs[i]);
            i += 1;
        }
    }
    out
}

/// Sound alike: the keys differ in about a third of their length at most (one letter always passes), half
/// when English was heard as Chinese or the other way round (肯贝 → commit), since pinyin can only get so
/// close.
pub fn sounds_alike(a: &str, b: &str) -> bool {
    let (x, y) = (phonetic_key(a), phonetic_key(b));
    if x.is_empty() || y.is_empty() {
        return false;
    }
    // Part of a word heard, the whole meant (dation → dictation).
    let (short, long) = if x.len() <= y.len() { (&x, &y) } else { (&y, &x) };
    if short.len() >= 3 && long.contains(short.as_str()) {
        return true;
    }
    let cross_script = has_han(a) != has_han(b);
    let allowed = ((x.len().max(y.len()) as f64) * if cross_script { 0.5 } else { 0.35 }) as usize;
    edit_distance(x.as_bytes(), y.as_bytes()) <= allowed.max(1)
}

pub fn edit_distance<T: PartialEq>(a: &[T], b: &[T]) -> usize {
    let mut row: Vec<usize> = (0..=b.len()).collect();
    for (i, ca) in a.iter().enumerate() {
        let mut diagonal = row[0];
        row[0] = i + 1;
        for (j, cb) in b.iter().enumerate() {
            let above = row[j + 1];
            row[j + 1] = (above + 1).min(row[j] + 1).min(diagonal + usize::from(ca != cb));
            diagonal = above;
        }
    }
    row[b.len()]
}

/// Plain English words ("push", "evaluate"): a fix that rewrites one is too risky to apply blindly, since
/// the same word is usually right. From the word list (Webster's Second, as on macOS).
pub fn is_english_word(text: &str) -> bool {
    let lower = text.to_lowercase();
    let words: Vec<&str> = lower.split(|c: char| !c.is_alphabetic()).filter(|w| !w.is_empty()).collect();
    !words.is_empty() && words.iter().all(|w| w.is_ascii() && dictionary().contains(*w))
}

/// A word as a spell checker would take it: in the list, or a plain inflection of one in it.
pub fn is_spelled_right(word: &str) -> bool {
    let w = word.to_lowercase();
    let dict = dictionary();
    if dict.contains(&w) {
        return true;
    }
    for (suffix, min_stem) in [("s", 3), ("es", 3), ("ed", 3), ("ing", 3), ("ly", 3), ("er", 3), ("est", 3)] {
        let Some(stem) = w.strip_suffix(suffix) else { continue };
        if stem.chars().count() < min_stem {
            continue;
        }
        if dict.contains(stem) || dict.contains(&format!("{stem}e")) {
            return true;
        }
        let s: Vec<char> = stem.chars().collect();
        if s.len() >= 2 && s[s.len() - 1] == s[s.len() - 2] && dict.contains(&s[..s.len() - 1].iter().collect::<String>()) {
            return true; // stopped
        }
        if let Some(base) = stem.strip_suffix('i')
            && dict.contains(&format!("{base}y"))
        {
            return true; // tried
        }
    }
    false
}

fn pinyin() -> &'static HashMap<char, String> {
    static TABLE: OnceLock<HashMap<char, String>> = OnceLock::new();
    TABLE.get_or_init(|| {
        include_str!("../resources/pinyin.txt")
            .lines()
            .filter_map(|line| {
                let mut cs = line.chars();
                let c = cs.next()?;
                let rest = cs.as_str();
                (!rest.is_empty()).then(|| (c, rest.to_string()))
            })
            .collect()
    })
}

fn dictionary() -> &'static HashSet<String> {
    static WORDS: OnceLock<HashSet<String>> = OnceLock::new();
    WORDS.get_or_init(|| {
        let mut text = String::new();
        flate2::read::GzDecoder::new(&include_bytes!("../resources/words.txt.gz")[..])
            .read_to_string(&mut text)
            .expect("the word list is valid gzip");
        text.lines().filter(|l| !l.is_empty()).map(str::to_lowercase).collect()
    })
}

// MARK: - What changed

/// English words and numbers as one token each; every other character on its own.
pub fn tokens(text: &str) -> Vec<String> {
    let mut tokens = Vec::new();
    let mut word = String::new();
    for ch in text.graphemes(true) {
        if is_ascii(ch) && (ch.as_bytes()[0].is_ascii_alphanumeric() || ch == "'") {
            word.push_str(ch);
        } else {
            if !word.is_empty() {
                tokens.push(std::mem::take(&mut word));
            }
            tokens.push(ch.to_string());
        }
    }
    if !word.is_empty() {
        tokens.push(word);
    }
    tokens
}

#[derive(Debug, Clone, PartialEq, serde::Serialize)]
pub struct Hunk {
    pub start: usize,
    pub removed: Vec<String>,
    pub added: Vec<String>,
}

/// Longest-common-subsequence diff of two token lists.
pub fn diff(a: &[String], b: &[String]) -> Vec<Hunk> {
    let (n, m) = (a.len(), b.len());
    let mut lcs = vec![vec![0u32; m + 1]; n + 1];
    for i in (0..n).rev() {
        for j in (0..m).rev() {
            lcs[i][j] = if a[i] == b[j] { lcs[i + 1][j + 1] + 1 } else { lcs[i + 1][j].max(lcs[i][j + 1]) };
        }
    }
    let mut hunks = Vec::new();
    let mut current: Option<Hunk> = None;
    let (mut i, mut j) = (0, 0);
    while i < n || j < m {
        if i < n && j < m && a[i] == b[j] {
            if let Some(h) = current.take() {
                hunks.push(h);
            }
            i += 1;
            j += 1;
        } else if j < m && (i == n || lcs[i][j + 1] >= lcs[i + 1][j]) {
            current.get_or_insert_with(|| Hunk { start: i, removed: vec![], added: vec![] }).added.push(b[j].clone());
            j += 1;
        } else {
            current.get_or_insert_with(|| Hunk { start: i, removed: vec![], added: vec![] }).removed.push(a[i].clone());
            i += 1;
        }
    }
    hunks.extend(current);
    hunks
}

/// Longer texts aren't compared: the table would be too big.
const MAX_CELLS: usize = 400_000;

/// The word substitutions between what was typed and what the user turned it into. Substitutions only:
/// added or deleted words are the user writing more, not fixing a mishearing. Nothing at all when the edit
/// looks like a rewrite rather than a fix.
/// Characters that make no word with the one next to them: particles, measure words, pronouns and the like.
const LIGHT: &str = "的了个让这那一把被给在是就都也和很太再又还着地得吗呢吧啊呀么我你他她它";

pub fn fixes(typed: &str, edited: &str) -> Vec<(String, String)> {
    let (a, b) = (tokens(typed), tokens(edited));
    if typed == edited || a.is_empty() || a.len() * b.len() > MAX_CELLS {
        return vec![];
    }
    let raw = diff(&a, &b);
    let changed: usize = raw.iter().map(|h| h.removed.len().max(h.added.len())).sum();
    // Changes separated by just a space are one change ("The Luga Halla" → "beluga Halluga").
    let mut hunks: Vec<Hunk> = Vec::new();
    for hunk in raw {
        if let Some(last) = hunks.last_mut() {
            let gap = &a[last.start + last.removed.len()..hunk.start];
            if gap.iter().all(|t| t.chars().all(char::is_whitespace)) {
                last.removed.extend(gap.iter().cloned().chain(hunk.removed));
                last.added.extend(gap.iter().cloned().chain(hunk.added));
                continue;
            }
        }
        hunks.push(hunk);
    }
    // Short phrases get some slack: fixing two words of "The Luga Halla." is still a fix.
    if !((changed * 2 <= a.len() || changed <= 4) && hunks.len() <= 6) {
        return vec![];
    }
    let is_word = |s: &str| length(s) >= 2 && s.is_ascii();
    let is_space = |s: &str| s.graphemes(true).all(|ch| is_whitespace(ch) || is_punctuation(ch));
    let mut result = Vec::new();
    for hunk in hunks {
        if hunk.removed.is_empty() || hunk.added.is_empty() {
            continue;
        }
        // Punctuation and spacing are style ("好吧。" → "好吧！"), not a mishearing.
        let all: String = hunk.removed.iter().chain(&hunk.added).map(String::as_str).collect();
        if !all.graphemes(true).any(|ch| is_letter(ch) || is_number(ch)) {
            continue;
        }
        let (mut removed, mut added) = (hunk.removed, hunk.added);
        let (mut start, mut end) = (hunk.start, hunk.start + removed.len());
        // A single Chinese character means little on its own (道 → 岛); keep a neighbour for context (大道 → 大岛),
        // the one after it when the one before is a particle or the like (的页面 → 页面, not 的页).
        loop {
            let joined = removed.concat();
            if length(&joined) >= 2 || is_word(&joined) {
                break;
            }
            let before = start > 0 && !is_space(&a[start - 1]);
            let after = end < a.len() && !is_space(&a[end]);
            let light = |t: &str| t.chars().count() == 1 && LIGHT.contains(t);
            if before && !(after && light(&a[start - 1]) && !light(&a[end])) {
                start -= 1;
                removed.insert(0, a[start].clone());
                added.insert(0, a[start].clone());
            } else if end < a.len() && !is_space(&a[end]) {
                removed.push(a[end].clone());
                added.push(a[end].clone());
                end += 1;
            } else {
                break;
            }
        }
        let (removed, added) = (removed.concat(), added.concat());
        let (heard, meant) = (trim_blanks(&removed), trim_blanks(&added));
        let (heard_len, meant_len) = (length(heard), length(meant));
        let has_letter = |s: &str| s.graphemes(true).any(is_letter);
        if heard == meant
            || !(2..=24).contains(&heard_len)
            || meant_len > 40
            || !(has_letter(heard) || has_letter(meant))
            || (heard.to_lowercase() == meant.to_lowercase() && heard_len <= 3)
        {
            continue;
        }
        result.push((heard.to_string(), meant.to_string()));
    }
    result
}

/// A piece of `edited` against `original`: text both share, or a change the caller vets.
#[derive(Debug, Clone, PartialEq, serde::Serialize)]
#[serde(untagged)]
pub enum Piece {
    Same { same: String },
    Change { removed: String, added: String },
}

/// `edited` cut into what it shares with `original` and the changes in between, in order.
pub fn pieces(original: &str, edited: &str) -> Vec<Piece> {
    let (a, b) = (tokens(original), tokens(edited));
    if a.len() * b.len() > MAX_CELLS {
        return vec![Piece::Same { same: edited.to_string() }];
    }
    let mut out = Vec::new();
    let mut i = 0;
    for hunk in diff(&a, &b) {
        if hunk.start > i {
            out.push(Piece::Same { same: a[i..hunk.start].concat() });
        }
        out.push(Piece::Change { removed: hunk.removed.concat(), added: hunk.added.concat() });
        i = hunk.start + hunk.removed.len();
    }
    if i < a.len() {
        out.push(Piece::Same { same: a[i..].concat() });
    }
    out
}

/// `edited` with its changes vetted: `vet` gets each change as (original, edited) text and returns what to
/// put there.
pub fn merge(original: &str, edited: &str, mut vet: impl FnMut(&str, &str) -> String) -> String {
    pieces(original, edited)
        .into_iter()
        .map(|piece| match piece {
            Piece::Same { same } => same,
            Piece::Change { removed, added } => vet(&removed, &added),
        })
        .collect()
}

/// `typed` with just the user's substitutions, where they made them: the training label for the audio.
/// What they added was them writing more, and what they deleted they did say.
pub fn substitutions(typed: &str, edited: &str) -> String {
    merge(typed, edited, |removed, added| {
        if removed.is_empty() || added.is_empty() { removed.to_string() } else { added.to_string() }
    })
}

/// Whether `text` has `term` in it: as a whole word, in any case, when the term is English.
pub fn contains_term(text: &str, term: &str) -> bool {
    if !term.is_ascii() {
        return text.contains(term);
    }
    let (hay, needle) = (text.to_ascii_lowercase(), term.to_ascii_lowercase());
    let (hay, needle) = (hay.as_bytes(), needle.as_bytes());
    let alnum = |b: Option<&u8>| b.is_some_and(u8::is_ascii_alphanumeric);
    (0..=hay.len().saturating_sub(needle.len())).any(|at| {
        hay.len() >= needle.len()
            && &hay[at..at + needle.len()] == needle
            && !alnum(at.checked_sub(1).and_then(|p| hay.get(p)))
            && !alnum(hay.get(at + needle.len()))
    })
}

// MARK: - Recognizer output

/// SenseVoice sometimes writes the end of an English word twice: a whole-word token followed by a piece
/// that repeats its ending ("pending" + "ending", "mus" + "use"). Such a word is fixed only when it is
/// misspelled as given and spelled right without the repeat, so real words ("singing", "papa") and names stay.
pub fn repeated_ending(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut run = String::new();
    let flush = |run: &mut String, out: &mut String| {
        if run.len() >= 5 {
            out.push_str(&repaired(run).unwrap_or_else(|| run.clone()));
        } else {
            out.push_str(run);
        }
        run.clear();
    };
    for c in text.chars() {
        if c.is_ascii_alphabetic() {
            run.push(c);
        } else {
            flush(&mut run, &mut out);
            out.push(c);
        }
    }
    flush(&mut run, &mut out);
    out
}

fn repaired(word: &str) -> Option<String> {
    if is_spelled_right(word) {
        return None;
    }
    let w = word.as_bytes(); // ASCII letters only
    // Longest repeat first: "visualualization" drops "ual", not a shorter accident.
    for length in (2..=w.len() / 2).rev() {
        for start in 0..=w.len() - 2 * length {
            if w[start..start + length] != w[start + length..start + 2 * length] {
                continue;
            }
            let fixed = format!("{}{}", &word[..start + length], &word[start + 2 * length..]);
            if is_spelled_right(&fixed) {
                return Some(fixed);
            }
        }
    }
    None
}

/// Two pieces' text: a space between them only where English goes on (a Latin letter or digit after a
/// Latin letter, digit or ASCII punctuation); Chinese and the like join directly. SenseVoice ends every piece
/// with 。 because the audio ends there, not because the sentence does (a cut most often falls mid-sentence), so
/// that one becomes a comma, which the correction model may still take out.
pub fn join(a: &str, b: &str) -> String {
    let (Some(last), Some(first)) = (a.chars().last(), b.chars().next()) else { return format!("{a}{b}") };
    if last == '。' && !is_punctuation(&first.to_string()) {
        return format!("{}，{b}", &a[..a.len() - '。'.len_utf8()]);
    }
    let latin = |c: char| c.is_ascii_alphanumeric();
    if latin(first) && (latin(last) || ".,!?;:".contains(last)) { format!("{a} {b}") } else { format!("{a}{b}") }
}

// MARK: - The text around the cursor

pub const BEFORE_LIMIT: usize = 400;
pub const AFTER_LIMIT: usize = 150;

/// The text up to `BEFORE_LIMIT` characters before the caret (a UTF-16 offset, as Accessibility and UI
/// Automation give it) and `AFTER_LIMIT` after it. A caret inside a character counts as the end.
pub fn around(text: &str, caret: i64) -> (String, String) {
    let units = text.encode_utf16().count() as i64;
    let caret = caret.clamp(0, units) as usize;
    // The byte offset of that UTF-16 offset, if it falls between two characters.
    let mut at = text.len();
    let mut seen = 0usize;
    for (byte, g) in text.grapheme_indices(true) {
        if seen == caret {
            at = byte;
            break;
        }
        seen += g.encode_utf16().count();
        if seen > caret {
            break;
        }
    }
    let (before, after) = text.split_at(at);
    let (before, after) = (without_cell_padding(before), without_cell_padding(after));
    let before_chars = chars(&before);
    let before: String = before_chars[before_chars.len().saturating_sub(BEFORE_LIMIT)..].concat();
    let after: String = after.graphemes(true).take(AFTER_LIMIT).collect();
    (before.trim().to_string(), after.trim().to_string())
}

/// The text without the NULs a terminal puts in for the second cell of a wide character: iTerm2 reports
/// "我们" on its screen as "我\0们\0".
pub fn without_cell_padding(text: &str) -> String {
    text.replace('\0', "")
}

// MARK: - Terminals

/// Terminal apps, by macOS bundle id or Windows program name. What a terminal shows is a screen, not a field:
/// a shell or tmux redraws it, wraps long lines with breaks of its own and draws borders around an input box,
/// so the text before the caret can't be trusted to show what live typing put there.
const TERMINALS: &[&str] = &[
    // macOS
    "com.googlecode.iterm2", "com.apple.terminal", "com.mitchellh.ghostty", "com.github.wez.wezterm",
    "net.kovidgoyal.kitty", "org.alacritty", "io.alacritty", "dev.warp.warp-stable", "co.zeit.hyper",
    "org.tabby", "com.termius-dmg.mac",
    // Windows
    "windowsterminal", "openconsole", "conhost", "wezterm-gui", "alacritty", "mintty", "putty", "kitty",
    "mobaxterm", "tabby", "hyper", "warp",
];

/// Whether `app` (a macOS bundle id, or a Windows program name with or without ".exe") is a terminal.
pub fn is_terminal(app: &str) -> bool {
    let app = app.trim().to_lowercase();
    let app = app.strip_suffix(".exe").unwrap_or(&app);
    TERMINALS.contains(&app)
}

/// The context without `typed` (text this dictation already put in the field) where it sits, just before
/// the cursor; None when nothing else is left.
pub fn without(before: &str, after: &str, typed: &str) -> Option<(String, String)> {
    let mut before = before.to_string();
    if let Some(at) = (!typed.is_empty()).then(|| before.rfind(typed)).flatten() {
        before.replace_range(at..at + typed.len(), "");
    } else if typed.ends_with(before.as_str()) {
        before.clear(); // a long draft: all that was kept before the cursor is its end
    }
    (!(before.is_empty() && after.is_empty())).then(|| (before, after.to_string()))
}

/// A word the speech decoder can favour: long enough not to match by accident.
pub fn hotword_usable(word: &str) -> bool {
    if word.is_ascii() { length(word) >= 3 } else { length(word) >= 2 }
}

/// Words worth favouring while recognizing: names and identifiers rather than everyday English (Jonathan,
/// useState, kubectl, P2S), nearest the cursor first, at most `limit`.
pub fn context_words(before: &str, after: &str, limit: usize) -> Vec<String> {
    let mut near = identifiers(before);
    near.reverse();
    near.extend(identifiers(after));
    let mut seen = HashSet::new();
    near.into_iter()
        .filter(|word| {
            let unusual = word[1..].chars().any(|c| c.is_uppercase())
                || word.chars().any(|c| c.is_ascii_digit() || c == '_')
                || !is_english_word(word);
            unusual && hotword_usable(word) && seen.insert(word.to_lowercase())
        })
        .take(limit)
        .collect()
}

/// `[A-Za-z][A-Za-z0-9_]{2,}`, left to right.
fn identifiers(s: &str) -> Vec<String> {
    let b = s.as_bytes();
    let tail = |c: u8| c.is_ascii_alphanumeric() || c == b'_';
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
        if end - i >= 3 {
            out.push(s[i..end].to_string());
        }
        i = end;
    }
    out
}
