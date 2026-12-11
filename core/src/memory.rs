//! Whole-word memory: the words the user corrected to, remembered by how the user says them.
//!
//! For each such word the memory keeps stretches of the speech model's encoder output where the user said it
//! (found by aligning the text the user ended up with to the recording). Reading a new recording, every
//! stretch is looked for with subsequence DTW; where one matches very closely, and the model itself finds the
//! word possible there, the words the model wrote for that stretch become the remembered word, whole. A less
//! close match becomes a hint for the correction model instead.
//!
//! Compared with the text fixes ("kiowway" → "Kilauea" only when misheard exactly so again), this catches the
//! same word misheard differently. Tried on the user's own recordings (research/knn-ctc): with 1205 recordings,
//! characters wrong went from 3.8% to 3.5% and the words in question came out right 51 times out of 137
//! instead of 11, with 6 recordings worse (4 of them really better: the reference itself was a mishearing
//! nobody fixed) and nobody else's speech changed.
//!
//! A study (`Study`) does that leave-one-out on the saved recordings, for the app's periodic report: what the
//! memory would have changed, which words it keeps, and the memory to use once the user says so.

use std::collections::{BTreeMap, HashMap, HashSet};

use serde::Serialize;

use crate::text;

/// A match this close (average cosine distance along the path) replaces the words…
pub const REPLACE_AT: f32 = 0.2;
/// …one this close becomes a hint for the correction model.
pub const HINT_AT: f32 = 0.3;
/// How much worse, per frame, the model may find the word than its own best reading of the stretch.
pub const GAP: f32 = 1.0;
/// Exemplars kept per word: the latest.
pub const PER_WORD: usize = 8;
/// A word the model already writes right this often, of the times it was said, isn't remembered.
pub const RIGHT_SHARE: f32 = 0.5;

// MARK: - The model's tokens

/// The speech model's pieces, for turning text into tokens and back.
pub struct Vocab {
    pieces: Vec<String>,
    index: HashMap<String, usize>,
    longest: usize,
}

impl Vocab {
    pub fn new(pieces: &[String]) -> Vocab {
        let mut index = HashMap::new();
        for (i, piece) in pieces.iter().enumerate() {
            if !piece.starts_with('<') {
                index.entry(piece.clone()).or_insert(i);
            }
        }
        let longest = pieces.iter().map(|p| p.chars().count()).max().unwrap_or(1);
        Vocab { pieces: pieces.to_vec(), index, longest }
    }

    pub fn len(&self) -> usize {
        self.pieces.len()
    }

    pub fn is_empty(&self) -> bool {
        self.pieces.is_empty()
    }

    /// The text of `ids`, as the apps write it: ▁ is a space, tags such as <|zh|> are left out.
    pub fn text(&self, ids: &[usize]) -> String {
        let joined: String = ids
            .iter()
            .filter_map(|&i| self.pieces.get(i))
            .filter(|p| !(p.starts_with("<|") && p.ends_with("|>")))
            .map(String::as_str)
            .collect();
        joined.replace('▁', " ").trim().to_string()
    }

    /// Tokens for `text`, as a sentence starting with a space: the longest piece at each point; a character no
    /// piece has (in any case) is left out.
    pub fn tokenize(&self, text: &str) -> Vec<usize> {
        self.spell(text, true)
    }

    /// Tokens for `text`, starting with a space (▁) only if `spaced`.
    pub fn spell(&self, text: &str, spaced: bool) -> Vec<usize> {
        let spaced = format!("{}{}", if spaced { "▁" } else { "" }, text.trim()).replace(' ', "▁");
        let chars: Vec<char> = spaced.chars().collect();
        let mut out = Vec::new();
        let mut i = 0;
        while i < chars.len() {
            let mut found = None;
            for j in (i + 1..=chars.len().min(i + self.longest)).rev() {
                let s: String = chars[i..j].iter().collect();
                if let Some(&id) = self.index.get(&s).or_else(|| self.index.get(&s.to_lowercase())) {
                    found = Some((id, j));
                    break;
                }
            }
            match found {
                Some((id, j)) => {
                    if self.pieces[id] != "▁" {
                        out.push(id);
                    }
                    i = j;
                }
                None => i += 1,
            }
        }
        out
    }

    fn bare(&self, id: usize) -> &str {
        self.pieces.get(id).map_or("", |p| p.trim_start_matches('▁'))
    }

    fn starts_latin(&self, id: usize) -> bool {
        self.bare(id).chars().next().is_some_and(|c| c.is_ascii_alphabetic())
    }

    fn ends_latin(&self, id: usize) -> bool {
        self.pieces.get(id).and_then(|p| p.chars().last()).is_some_and(|c| c.is_ascii())
    }

    fn starts_word(&self, id: usize) -> bool {
        self.pieces.get(id).is_some_and(|p| p.starts_with('▁'))
    }
}

/// Whether `word` is in `text`: English in any case, anything else as written.
pub fn says(text: &str, word: &str) -> bool {
    if word.is_ascii() { text.to_ascii_lowercase().contains(&word.to_ascii_lowercase()) } else { text.contains(word) }
}

// MARK: - Alignment and matching

/// Log-probabilities by frame and token.
pub trait Scores {
    fn frames(&self) -> usize;
    fn at(&self, frame: usize, token: usize) -> f32;
    /// The best token's log-probability at `frame`.
    fn best(&self, frame: usize) -> f32;
}

/// All of a recording's scores, frames × vocabulary.
pub struct Full<'a> {
    pub logp: &'a [f32],
    pub frames: usize,
    pub vocabulary: usize,
}

impl Scores for Full<'_> {
    fn frames(&self) -> usize {
        self.frames
    }
    fn at(&self, frame: usize, token: usize) -> f32 {
        self.logp[frame * self.vocabulary + token]
    }
    fn best(&self, frame: usize) -> f32 {
        self.logp[frame * self.vocabulary..(frame + 1) * self.vocabulary].iter().copied().fold(f32::NEG_INFINITY, f32::max)
    }
}

/// CTC Viterbi over frames `lo..hi`: the best score of a path spelling `labels`, and for each frame the label
/// it is on (None: a blank). None when no path does.
pub fn viterbi(s: &dyn Scores, lo: usize, hi: usize, blank: usize, labels: &[usize]) -> Option<(f32, Vec<Option<usize>>)> {
    let t_len = hi.saturating_sub(lo);
    if labels.is_empty() || t_len < labels.len() {
        return None;
    }
    let states = 2 * labels.len() + 1;
    let label = |k: usize| if k.is_multiple_of(2) { blank } else { labels[k / 2] };
    let mut score = vec![f32::NEG_INFINITY; states];
    let mut back = vec![0u8; t_len * states];
    score[0] = s.at(lo, blank);
    score[1] = s.at(lo, label(1));
    for t in 1..t_len {
        let mut next = vec![f32::NEG_INFINITY; states];
        for k in 0..states {
            let mut best = (score[k], 0u8);
            if k >= 1 && score[k - 1] > best.0 {
                best = (score[k - 1], 1);
            }
            if k >= 3 && k % 2 == 1 && label(k) != label(k - 2) && score[k - 2] > best.0 {
                best = (score[k - 2], 2);
            }
            if best.0 > f32::NEG_INFINITY {
                next[k] = best.0 + s.at(lo + t, label(k));
                back[t * states + k] = best.1;
            }
        }
        score = next;
    }
    let mut k = if score[states - 1] >= score[states - 2] { states - 1 } else { states - 2 };
    let total = score[k];
    if !total.is_finite() {
        return None;
    }
    let mut on = vec![None; t_len];
    for t in (0..t_len).rev() {
        on[t] = (k % 2 == 1).then_some(k / 2);
        k -= back[t * states + k] as usize;
    }
    Some((total, on))
}

/// Subsequence DTW of exemplar `ex` (L rows) anywhere in `q` (T rows), rows of `dim` unit vectors; the slope
/// between 1/2 and 2 (the user said it at about the same speed, up to twice as slow or fast). For each end
/// frame: the average cosine distance along the best path ending there, and where that path starts.
pub fn sdtw(ex: &[f32], q: &[f32], dim: usize) -> (Vec<f32>, Vec<usize>) {
    let (l, t_len) = (ex.len() / dim, q.len() / dim);
    if l == 0 || t_len == 0 {
        return (vec![], vec![]);
    }
    let cost: Vec<f32> = (0..l)
        .flat_map(|i| {
            let e = &ex[i * dim..(i + 1) * dim];
            (0..t_len).map(move |t| 1.0 - e.iter().zip(&q[t * dim..(t + 1) * dim]).map(|(a, b)| a * b).sum::<f32>())
        })
        .collect();
    let c = |i: usize, t: usize| cost[i * t_len + t];
    let inf = f32::INFINITY;
    // Per row: total cost, steps, start.
    let mut rows: Vec<(Vec<f32>, Vec<f32>, Vec<usize>)> = Vec::with_capacity(l);
    rows.push(((0..t_len).map(|t| c(0, t)).collect(), vec![1.0; t_len], (0..t_len).collect()));
    for i in 1..l {
        let (mut d, mut n, mut st) = (vec![inf; t_len], vec![1.0; t_len], vec![0; t_len]);
        for t in 0..t_len {
            let mut best = (inf, 1.0f32, 0usize, inf);
            let mut consider = |total: f32, steps: f32, start: usize| {
                let avg = total / steps;
                if avg < best.3 {
                    best = (total, steps, start, avg);
                }
            };
            let prev = &rows[i - 1];
            if t >= 1 {
                consider(prev.0[t - 1] + c(i, t), prev.1[t - 1] + 1.0, prev.2[t - 1]);
            }
            if t >= 2 {
                consider(prev.0[t - 2] + c(i, t - 1) + c(i, t), prev.1[t - 2] + 2.0, prev.2[t - 2]);
            }
            if i >= 2 && t >= 1 {
                let before = &rows[i - 2];
                consider(before.0[t - 1] + c(i - 1, t) + c(i, t), before.1[t - 1] + 2.0, before.2[t - 1]);
            }
            if best.3.is_finite() {
                (d[t], n[t], st[t]) = (best.0, best.1, best.2);
            }
        }
        rows.push((d, n, st));
    }
    let (d, n, st) = rows.pop().unwrap();
    (d.iter().zip(&n).map(|(d, n)| d / n).collect(), st)
}

/// Rows scaled to unit length.
pub fn unit(rows: &[f32], dim: usize) -> Vec<f32> {
    let mut out = rows.to_vec();
    for row in out.chunks_mut(dim) {
        let norm = row.iter().map(|x| x * x).sum::<f32>().sqrt().max(1e-6);
        row.iter_mut().for_each(|x| *x /= norm);
    }
    out
}

/// A remembered word found in a recording.
#[derive(Clone, Debug)]
struct Found {
    cost: f32,
    word: usize,
    start: usize,
    end: usize,
}

/// The best match of each exemplar in `enc`, as close as `at` or closer.
fn find(exemplars: &[(usize, &[f32])], enc: &[f32], dim: usize, at: f32) -> Vec<Found> {
    let frames = enc.len() / dim;
    let mut out = Vec::new();
    for &(word, ex) in exemplars {
        if ex.len() / dim > 2 * frames {
            continue;
        }
        let (cost, start) = sdtw(ex, enc, dim);
        if let Some((end, &c)) = cost.iter().enumerate().min_by(|a, b| a.1.total_cmp(b.1))
            && c <= at
        {
            out.push(Found { cost: c, word, start: start[end], end });
        }
    }
    out.sort_by(|a, b| a.cost.total_cmp(&b.cost));
    out
}

/// Tokens with the frame each is said on, edited word by word.
struct Decoded<'a> {
    vocab: &'a Vocab,
    ids: Vec<usize>,
    frames: Vec<usize>,
}

impl Decoded<'_> {
    /// Token range [a, b) widened to whole English words (a piece goes on a word unless it starts with ▁).
    fn word_span(&self, mut a: usize, mut b: usize) -> (usize, usize) {
        let v = self.vocab;
        let latin = |i: usize| v.starts_latin(self.ids[i]);
        while a > 0 && a < self.ids.len() && latin(a) && !v.starts_word(self.ids[a]) && latin(a - 1) {
            a -= 1;
        }
        while b < self.ids.len() && latin(b) && !v.starts_word(self.ids[b]) && b > 0 && latin(b - 1) {
            b += 1;
        }
        (a, b)
    }

    /// The tokens said on frames start..=end, as a token range (whole English words); None if none are.
    fn span(&self, start: usize, end: usize) -> Option<(usize, usize)> {
        let inside: Vec<usize> = (0..self.ids.len()).filter(|&i| (start..=end).contains(&self.frames[i])).collect();
        Some(self.word_span(*inside.first()?, inside.last()? + 1))
    }

    /// Replaces the tokens said on frames start..=end by `ids`.
    fn replace(&mut self, start: usize, end: usize, ids: &[usize]) -> bool {
        let Some((a, b)) = self.span(start, end) else { return false };
        if self.ids[a..b] == *ids || ids.is_empty() {
            return false;
        }
        let v = self.vocab;
        let mut ids = ids.to_vec();
        // Spaced as the model had it there (none after Chinese: 这个blog), or apart from English just before.
        let spaced = v.starts_word(self.ids[a]) || (a > 0 && v.ends_latin(self.ids[a - 1]) && v.starts_latin(ids[0]));
        if !spaced && v.starts_word(ids[0]) {
            let bare = v.spell(&v.text(&ids), false);
            if !bare.is_empty() {
                ids = bare;
            }
        } else if spaced
            && !v.starts_word(ids[0])
            && let Some(&space) = v.index.get("▁")
        {
            ids.insert(0, space);
        }
        let (f0, f1) = (self.frames[a], self.frames[b - 1]);
        let n = ids.len();
        let frames: Vec<usize> = (0..n).map(|k| if n == 1 { f0 } else { f0 + (f1 - f0) * k / (n - 1) }).collect();
        self.ids.splice(a..b, ids);
        self.frames.splice(a..b, frames);
        true
    }
}

/// How much worse, per frame, the model finds `word` on frames start..=end (and a little around) than its
/// own best reading of them. Infinite where it can't spell the word there at all.
fn gap(s: &dyn Scores, blank: usize, word: &[usize], start: usize, end: usize) -> f32 {
    let lo = start.saturating_sub(2);
    let hi = (end + 3).min(s.frames());
    if hi <= lo {
        return f32::INFINITY;
    }
    let Some((score, _)) = viterbi(s, lo, hi, blank, word) else { return f32::INFINITY };
    let best: f32 = (lo..hi).map(|t| s.best(t)).sum();
    (best - score) / (hi - lo) as f32
}

/// A word a less close match suggests: what the model wrote there, and the remembered word.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct Hint {
    pub heard: String,
    pub word: String,
}

/// What a recording comes out as with the memory: its tokens, the words put in (word, distance, gap), hints.
struct Applied {
    ids: Vec<usize>,
    used: Vec<(usize, f32, f32)>,
    hints: Vec<(usize, String)>,
}

#[allow(clippy::too_many_arguments)]
fn apply_found(
    vocab: &Vocab,
    s: &dyn Scores,
    blank: usize,
    ids: &[usize],
    frames: &[usize],
    found: &[Found],
    spell: &[Vec<usize>],
    params: &Params,
) -> Applied {
    let mut out = Decoded { vocab, ids: ids.to_vec(), frames: frames.to_vec() };
    let mut taken = vec![false; s.frames()];
    let (mut used, mut hints) = (Vec::new(), Vec::new());
    for f in found {
        if f.cost > params.hint_at || f.end >= taken.len() || taken[f.start..=f.end].iter().any(|&x| x) {
            continue;
        }
        let word = &spell[f.word];
        let g = gap(s, blank, word, f.start, f.end);
        if g > params.gap {
            continue;
        }
        if f.cost <= params.replace_at {
            if out.replace(f.start, f.end, word) {
                taken[f.start..=f.end].iter_mut().for_each(|x| *x = true);
                used.push((f.word, f.cost, g));
            }
        } else if let Some((a, b)) = out.span(f.start, f.end) {
            let heard = vocab.text(&out.ids[a..b]);
            if !heard.is_empty() && heard.to_lowercase() != vocab.text(word).to_lowercase() {
                taken[f.start..=f.end].iter_mut().for_each(|x| *x = true);
                hints.push((f.word, heard));
            }
        }
    }
    Applied { ids: out.ids, used, hints }
}

/// The thresholds.
#[derive(Clone, Debug, serde::Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Params {
    pub replace_at: f32,
    pub hint_at: f32,
    pub gap: f32,
}

impl Default for Params {
    fn default() -> Params {
        Params { replace_at: REPLACE_AT, hint_at: HINT_AT, gap: GAP }
    }
}

/// Where in a recording each occurrence of `words` is said: (word index, first frame, last frame), from
/// aligning `reference` (the text the user ended up with) to the recording.
fn occurrences(vocab: &Vocab, s: &dyn Scores, blank: usize, reference: &str, words: &[String]) -> Vec<(usize, usize, usize)> {
    let ids = vocab.tokenize(reference);
    let Some((_, on)) = viterbi(s, 0, s.frames(), blank, &ids) else { return vec![] };
    let pieces: Vec<String> = ids.iter().map(|&i| vocab.pieces[i].replace('▁', " ")).collect();
    let mut offsets = vec![0usize];
    for p in &pieces {
        offsets.push(offsets.last().unwrap() + p.chars().count());
    }
    let flat: String = pieces.concat();
    let lower = flat.to_ascii_lowercase();
    let mut out = Vec::new();
    for (w, word) in words.iter().enumerate() {
        let (hay, needle) = if word.is_ascii() { (&lower, word.to_ascii_lowercase()) } else { (&flat, word.clone()) };
        let chars: Vec<char> = hay.chars().collect();
        let n: Vec<char> = needle.chars().collect();
        if n.is_empty() {
            continue;
        }
        let mut at = 0;
        while at + n.len() <= chars.len() {
            if chars[at..at + n.len()] == n[..] {
                let (from, to) = (at, at + n.len());
                // Pieces from the one holding the first character to the one holding the last.
                let a = offsets.partition_point(|&o| o <= from) - 1;
                let b = offsets.partition_point(|&o| o < to);
                let frames: Vec<usize> = (0..on.len()).filter(|&t| on[t].is_some_and(|k| k >= a && k < b)).collect();
                if let (Some(&f0), Some(&f1)) = (frames.first(), frames.last()) {
                    out.push((w, f0.saturating_sub(1), (f1 + 1).min(s.frames() - 1)));
                }
                at = to;
            } else {
                at += 1;
            }
        }
    }
    out
}

fn greedy(s: &dyn Scores, blank: usize, vocabulary: usize) -> (Vec<usize>, Vec<usize>) {
    let (mut ids, mut frames) = (Vec::new(), Vec::new());
    let mut prev = usize::MAX;
    for t in 0..s.frames() {
        let best = (0..vocabulary).max_by(|&a, &b| s.at(t, a).total_cmp(&s.at(t, b))).unwrap_or(blank);
        if best != prev && best != blank {
            ids.push(best);
            frames.push(t);
        }
        prev = best;
    }
    (ids, frames)
}

// MARK: - The memory in use

/// A stretch of a recording where the user said a word: rows of the encoder output, unit length.
#[derive(Clone, Debug, PartialEq)]
pub struct Exemplar {
    pub word: String,
    pub dim: usize,
    pub frames: Vec<f32>,
}

/// The memory the app reads with.
pub struct Memory {
    vocab: Vocab,
    exemplars: Vec<Exemplar>,
    words: Vec<String>,
    spell: Vec<Vec<usize>>,
}

impl Memory {
    pub fn new(pieces: &[String]) -> Memory {
        Memory { vocab: Vocab::new(pieces), exemplars: vec![], words: vec![], spell: vec![] }
    }

    pub fn exemplars(&self) -> &[Exemplar] {
        &self.exemplars
    }

    /// The words remembered, each with how many times it was heard.
    pub fn words(&self) -> Vec<(String, usize)> {
        let mut count: BTreeMap<&str, usize> = BTreeMap::new();
        for e in &self.exemplars {
            *count.entry(&e.word).or_default() += 1;
        }
        count.into_iter().map(|(w, n)| (w.to_string(), n)).collect()
    }

    pub fn set(&mut self, exemplars: Vec<Exemplar>) {
        self.words = exemplars.iter().map(|e| e.word.clone()).collect::<HashSet<_>>().into_iter().collect();
        self.words.sort();
        self.spell = self.words.iter().map(|w| self.vocab.tokenize(w)).collect();
        self.exemplars = exemplars;
    }

    /// Keeps only `words` (the user dropped a fix).
    pub fn retain(&mut self, words: &[String]) {
        let keep: HashSet<&String> = words.iter().collect();
        let exemplars = self.exemplars.iter().filter(|e| keep.contains(&e.word)).cloned().collect();
        self.set(exemplars);
    }

    /// `tokens` read from these scores and encoder output, with the remembered words put in where they match
    /// closely, and the hints from less close matches.
    #[allow(clippy::too_many_arguments)]
    pub fn apply(&self, logp: &[f32], frames: usize, vocabulary: usize, blank: usize, enc: &[f32], dim: usize,
                 tokens: &[usize], params: &Params) -> (Vec<usize>, Vec<Hint>) {
        if self.exemplars.is_empty() || dim == 0 || enc.len() < frames * dim || logp.len() < frames * vocabulary {
            return (tokens.to_vec(), vec![]);
        }
        let Some(at) = crate::pieces::align(logp, frames, vocabulary, blank, tokens) else { return (tokens.to_vec(), vec![]) };
        let index: HashMap<&str, usize> = self.words.iter().enumerate().map(|(i, w)| (w.as_str(), i)).collect();
        let list: Vec<(usize, &[f32])> = self
            .exemplars
            .iter()
            .filter(|e| e.dim == dim)
            .map(|e| (index[e.word.as_str()], e.frames.as_slice()))
            .collect();
        let enc = unit(&enc[..frames * dim], dim);
        let found = find(&list, &enc, dim, params.hint_at);
        let s = Full { logp, frames, vocabulary };
        let applied = apply_found(&self.vocab, &s, blank, tokens, &at, &found, &self.spell, params);
        let hints = applied.hints.into_iter().map(|(w, heard)| Hint { heard, word: self.words[w].clone() }).collect();
        (applied.ids, hints)
    }

    /// The memory as bytes: "CWM1", the count, then each exemplar (word, dim, rows, floats), little-endian.
    pub fn to_bytes(&self) -> Vec<u8> {
        let mut out = b"CWM1".to_vec();
        out.extend((self.exemplars.len() as u32).to_le_bytes());
        for e in &self.exemplars {
            out.extend((e.word.len() as u32).to_le_bytes());
            out.extend(e.word.as_bytes());
            out.extend((e.dim as u32).to_le_bytes());
            out.extend(((e.frames.len() / e.dim.max(1)) as u32).to_le_bytes());
            for x in &e.frames {
                out.extend(x.to_le_bytes());
            }
        }
        out
    }

    pub fn from_bytes(&mut self, bytes: &[u8]) -> Result<(), String> {
        let mut at = 0;
        let mut take = |n: usize| -> Result<&[u8], String> {
            let part = bytes.get(at..at + n).ok_or("word memory file is cut short")?;
            at += n;
            Ok(part)
        };
        if take(4)? != b"CWM1" {
            return Err("not a word memory file".into());
        }
        let u32_at = |b: &[u8]| u32::from_le_bytes([b[0], b[1], b[2], b[3]]) as usize;
        let count = u32_at(take(4)?);
        let mut exemplars = Vec::with_capacity(count.min(100_000));
        for _ in 0..count {
            let len = u32_at(take(4)?);
            let word = String::from_utf8(take(len)?.to_vec()).map_err(|_| "word memory file has a bad word")?;
            let dim = u32_at(take(4)?);
            let rows = u32_at(take(4)?);
            let floats = take(dim.checked_mul(rows).and_then(|n| n.checked_mul(4)).ok_or("bad size")?)?;
            let frames = floats.as_chunks::<4>().0.iter().map(|b| f32::from_le_bytes(*b)).collect();
            exemplars.push(Exemplar { word, dim, frames });
        }
        self.set(exemplars);
        Ok(())
    }
}

// MARK: - The study behind the periodic report

/// A saved recording as the study keeps it: what the model wrote, where, and only the scores the study needs.
struct Sample {
    id: String,
    reference: String,
    edited: bool,
    ids: Vec<usize>,
    frames: Vec<usize>,
    enc: Vec<f32>,
    /// Scores of the blank and of the words' tokens, frames × columns, and each frame's best.
    cols: Vec<f32>,
    best: Vec<f32>,
    /// (word, first frame, last frame) where the user said one of the words.
    said: Vec<(usize, usize, usize)>,
}

/// A sample's scores, cut down to the columns the study looks at.
struct Cut<'a> {
    sample: &'a Sample,
    column: &'a HashMap<usize, usize>,
}

impl Scores for Cut<'_> {
    fn frames(&self) -> usize {
        self.sample.best.len()
    }
    fn at(&self, frame: usize, token: usize) -> f32 {
        self.column.get(&token).map_or(f32::NEG_INFINITY, |&c| self.sample.cols[frame * self.column.len() + c])
    }
    fn best(&self, frame: usize) -> f32 {
        self.sample.best[frame]
    }
}

/// Leave-one-out on the user's saved recordings: what the memory would have done to each, had it known the
/// others.
pub struct Study {
    vocab: Vocab,
    words: Vec<String>,
    spell: Vec<Vec<usize>>,
    column: HashMap<usize, usize>,
    blank: usize,
    dim: usize,
    samples: Vec<Sample>,
    chosen: Vec<Exemplar>,
    fixes: Vec<crate::learned::Fix>,
}

/// What the study found, for the report.
#[derive(Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Report {
    pub recordings: usize,
    pub edited: usize,
    /// Characters wrong per hundred, without and with the memory.
    pub before: f64,
    pub after: f64,
    /// Times one of the kept words was said, and how often the model / the memory got it right.
    pub said: usize,
    pub right_before: usize,
    pub right_after: usize,
    pub better: usize,
    pub worse: usize,
    pub words: Vec<WordReport>,
    /// Words left out, and why ("right": the model writes it right; "unused": it changed nothing; "worse": it made more recordings worse
    /// than better; "rejected": the user said no). A word said only once stays: matched against all the other
    /// recordings, any change it makes is a mistake, so the study sees whether it makes any.
    pub left_out: Vec<(String, String)>,
    pub changes: Vec<Change>,
}

#[derive(Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct WordReport {
    pub word: String,
    pub said: usize,
    pub model_right: usize,
    pub better: usize,
    pub worse: usize,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Change {
    pub id: String,
    /// "better", "worse" or "same".
    pub verdict: String,
    pub before: String,
    pub after: String,
    pub reference: String,
    pub words: Vec<String>,
}

/// Characters for scoring: no punctuation, no spaces, lower case.
fn plain(s: &str) -> Vec<char> {
    s.to_lowercase().chars().filter(|c| !c.is_whitespace() && !text::is_punctuation(&c.to_string())).collect()
}

fn errors(hyp: &str, reference: &str) -> usize {
    text::edit_distance(&plain(hyp), &plain(reference))
}

impl Study {
    /// `words`: the words to remember (`learned::memory_words`).
    pub fn new(pieces: &[String], words: &[String], blank: usize) -> Study {
        let vocab = Vocab::new(pieces);
        let spell: Vec<Vec<usize>> = words.iter().map(|w| vocab.tokenize(w)).collect();
        let mut column = HashMap::new();
        for &t in std::iter::once(&blank).chain(spell.iter().flatten()) {
            let n = column.len();
            column.entry(t).or_insert(n);
        }
        Study { vocab, words: words.to_vec(), spell, column, blank, dim: 0, samples: vec![], chosen: vec![], fixes: vec![] }
    }

    /// The learned fixes the app applies to what it reads (with the memory or without).
    pub fn set_fixes(&mut self, fixes: Vec<crate::learned::Fix>) {
        self.fixes = fixes;
    }

    /// The text the app types for `ids`.
    fn typed(&self, ids: &[usize]) -> String {
        let text = self.vocab.text(ids);
        if self.fixes.is_empty() { text } else { crate::learned::apply(&self.fixes, &text) }
    }

    /// One saved recording: its scores and encoder output, the text the user ended up with, and what the app reads
    /// there without the memory (`tokens`; None: the model's best reading). Oldest first.
    #[allow(clippy::too_many_arguments)]
    pub fn add(&mut self, id: &str, reference: &str, edited: bool, logp: &[f32], frames: usize, vocabulary: usize,
               enc: &[f32], dim: usize, tokens: Option<&[usize]>) -> Result<(), String> {
        if frames == 0 || logp.len() < frames * vocabulary || enc.len() < frames * dim || dim == 0 {
            return Err("scores or encoder output too short".into());
        }
        if self.dim != 0 && self.dim != dim {
            return Err("encoder output of another size".into());
        }
        self.dim = dim;
        let full = Full { logp, frames, vocabulary };
        let (ids, at) = match tokens.and_then(|t| Some((t.to_vec(), crate::pieces::align(logp, frames, vocabulary, self.blank, t)?))) {
            Some(read) => read,
            None => greedy(&full, self.blank, vocabulary),
        };
        let said = occurrences(&self.vocab, &full, self.blank, reference, &self.words);
        let n = self.column.len();
        let mut cols = vec![f32::NEG_INFINITY; frames * n];
        for (&token, &c) in &self.column {
            if token < vocabulary {
                for t in 0..frames {
                    cols[t * n + c] = full.at(t, token);
                }
            }
        }
        let best = (0..frames).map(|t| full.best(t)).collect();
        self.samples.push(Sample {
            id: id.to_string(),
            reference: reference.to_string(),
            edited,
            ids,
            frames: at,
            enc: unit(&enc[..frames * dim], dim),
            cols,
            best,
            said,
        });
        Ok(())
    }

    /// Runs the study: every recording read with exemplars from all the others; words the model already writes
    /// right, said only once, or doing more harm than good are left out (`rejected` too), and the rest are
    /// scored again without them.
    pub fn run(&mut self, params: &Params, rejected: &[String]) -> Report {
        let dim = self.dim.max(1);
        let n = self.samples.len();
        let base: Vec<String> = self.samples.iter().map(|s| self.typed(&s.ids)).collect();
        // Every exemplar: (sample, word, rows).
        let exemplars: Vec<(usize, usize, &[f32])> = self
            .samples
            .iter()
            .enumerate()
            .flat_map(|(i, s)| s.said.iter().map(move |&(w, f0, f1)| (i, w, &s.enc[f0 * dim..(f1 + 1) * dim])))
            .collect();

        // Words: said, and how often the model already wrote them right.
        let said_in: Vec<Vec<usize>> =
            (0..self.words.len()).map(|w| (0..n).filter(|&i| says(&self.samples[i].reference, &self.words[w])).collect()).collect();
        let mut left_out = Vec::new();
        let mut active: Vec<bool> = vec![true; self.words.len()];
        for (w, word) in self.words.iter().enumerate() {
            let said = &said_in[w];
            let right = said.iter().filter(|&&i| says(&base[i], word)).count();
            let reason = if rejected.contains(word) {
                Some("rejected")
            } else if said.is_empty() || exemplars.iter().all(|e| e.1 != w) {
                Some("unheard")
            } else if right as f32 >= RIGHT_SHARE * said.len() as f32 {
                Some("right")
            } else {
                None
            };
            if let Some(reason) = reason {
                active[w] = false;
                if reason != "unheard" {
                    left_out.push((word.clone(), reason.to_string()));
                }
            }
        }

        // Matches, once: each recording against every exemplar from the others.
        let threads = std::thread::available_parallelism().map_or(4, |n| n.get()).min(16);
        let found: Vec<Vec<Found>> = {
            let chunk = n.div_ceil(threads).max(1);
            let samples = &self.samples;
            let exemplars = &exemplars;
            let active = &active;
            std::thread::scope(|scope| {
                let handles: Vec<_> = (0..n)
                    .step_by(chunk)
                    .map(|from| {
                        scope.spawn(move || {
                            (from..(from + chunk).min(n))
                                .map(|i| {
                                    let others: Vec<(usize, &[f32])> = exemplars
                                        .iter()
                                        .filter(|e| e.0 != i && active[e.1])
                                        .map(|e| (e.1, e.2))
                                        .collect();
                                    find(&others, &samples[i].enc, dim, params.hint_at)
                                })
                                .collect::<Vec<_>>()
                        })
                    })
                    .collect();
                handles.into_iter().flat_map(|h| h.join().unwrap_or_default()).collect()
            })
        };

        let score = |active: &[bool]| -> Vec<(String, Vec<usize>)> {
            (0..n)
                .map(|i| {
                    let s = &self.samples[i];
                    let cut = Cut { sample: s, column: &self.column };
                    let mine: Vec<Found> = found[i].iter().filter(|f| active[f.word]).cloned().collect();
                    let applied = apply_found(&self.vocab, &cut, self.blank, &s.ids, &s.frames, &mine, &self.spell, params);
                    (self.typed(&applied.ids), applied.used.iter().map(|u| u.0).collect())
                })
                .collect()
        };
        let verdict = |i: usize, out: &str| {
            let (b, a) = (errors(&base[i], &self.samples[i].reference), errors(out, &self.samples[i].reference));
            a.cmp(&b)
        };

        // A word that made more recordings worse than better goes, and the rest are scored again.
        let first = score(&active);
        for w in 0..self.words.len() {
            if !active[w] {
                continue;
            }
            let (mut good, mut bad) = (0, 0);
            for (i, (out, used)) in first.iter().enumerate() {
                if used.contains(&w) {
                    match verdict(i, out) {
                        std::cmp::Ordering::Less => good += 1,
                        std::cmp::Ordering::Greater => bad += 1,
                        _ => {}
                    }
                }
            }
            // Kept only where it made more recordings better than worse: a word that changed nothing here only
            // costs time and risks a wrong fix.
            if bad > good || good == 0 {
                active[w] = false;
                left_out.push((self.words[w].clone(), if good == 0 && bad == 0 { "unused" } else { "worse" }.into()));
            }
        }
        let outs = score(&active);

        let total: usize = self.samples.iter().map(|s| plain(&s.reference).len()).sum::<usize>().max(1);
        let mut report = Report {
            recordings: n,
            edited: self.samples.iter().filter(|s| s.edited).count(),
            before: 100.0 * (0..n).map(|i| errors(&base[i], &self.samples[i].reference)).sum::<usize>() as f64 / total as f64,
            after: 100.0 * (0..n).map(|i| errors(&outs[i].0, &self.samples[i].reference)).sum::<usize>() as f64 / total as f64,
            left_out,
            ..Default::default()
        };
        let mut per_word: Vec<WordReport> = Vec::new();
        for (w, word) in self.words.iter().enumerate() {
            if !active[w] {
                continue;
            }
            let said = &said_in[w];
            report.said += said.len();
            let model_right = said.iter().filter(|&&i| says(&base[i], word)).count();
            report.right_before += model_right;
            report.right_after += said.iter().filter(|&&i| says(&outs[i].0, word)).count();
            per_word.push(WordReport { word: word.clone(), said: said.len(), model_right, ..Default::default() });
        }
        for (i, (out, used)) in outs.iter().enumerate() {
            if *out == base[i] {
                continue;
            }
            let v = verdict(i, out);
            let name = match v {
                std::cmp::Ordering::Less => {
                    report.better += 1;
                    "better"
                }
                std::cmp::Ordering::Greater => {
                    report.worse += 1;
                    "worse"
                }
                _ => "same",
            };
            for &w in used {
                if let Some(r) = per_word.iter_mut().find(|r| r.word == self.words[w]) {
                    match v {
                        std::cmp::Ordering::Less => r.better += 1,
                        std::cmp::Ordering::Greater => r.worse += 1,
                        _ => {}
                    }
                }
            }
            report.changes.push(Change {
                id: self.samples[i].id.clone(),
                verdict: name.into(),
                before: base[i].clone(),
                after: out.clone(),
                reference: self.samples[i].reference.clone(),
                words: used.iter().map(|&w| self.words[w].clone()).collect(),
            });
        }
        per_word.sort_by(|a, b| (b.better, b.said).cmp(&(a.better, a.said)).then(a.word.cmp(&b.word)));
        report.words = per_word;

        // The memory to use: the latest exemplars of each kept word.
        let mut chosen = Vec::new();
        for w in (0..self.words.len()).filter(|&w| active[w]) {
            let mine: Vec<&(usize, usize, &[f32])> = exemplars.iter().filter(|e| e.1 == w).collect();
            for e in mine.iter().rev().take(PER_WORD) {
                chosen.push(Exemplar { word: self.words[w].clone(), dim, frames: e.2.to_vec() });
            }
        }
        self.chosen = chosen;
        report
    }

    /// The memory the last run chose.
    pub fn memory(&self) -> Vec<Exemplar> {
        self.chosen.clone()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn pieces() -> Vec<String> {
        ["<blk>", "▁", "▁我", "我", "们", "去", "▁Jet", "son", "▁jason", "jason", "用", "的", "▁use", "，", "。", "八", "戒", "界", "Jet"]
            .iter()
            .map(|s| s.to_string())
            .collect()
    }

    #[test]
    fn text_and_tokens() {
        let v = Vocab::new(&pieces());
        let ids = v.tokenize("我们用Jetson");
        assert_eq!(v.text(&ids), "我们用Jetson");
        assert_eq!(v.tokenize("我 们"), v.tokenize("我们")[..1].iter().chain(&v.tokenize("们")).copied().collect::<Vec<_>>());
        // A character no piece has is left out; case doesn't matter where only one exists.
        assert_eq!(v.text(&v.tokenize("我X们")), "我们");
        assert_eq!(v.text(&v.tokenize("JASON")), "jason");
        assert_eq!(v.spell("Jetson", false).iter().map(|&i| v.pieces[i].as_str()).collect::<Vec<_>>(), ["Jet", "son"]);
    }

    /// A word put in where the model wrote something else is spaced as the model had it there.
    #[test]
    fn a_replacement_keeps_the_spacing_around_it() {
        let p = pieces();
        let v = Vocab::new(&p);
        let id = |s: &str| p.iter().position(|x| x == s).unwrap();
        let word = v.tokenize("Jetson");
        let put = |ids: Vec<usize>, at: usize| {
            let frames: Vec<usize> = (0..ids.len()).collect();
            let mut d = Decoded { vocab: &v, ids, frames };
            assert!(d.replace(at, at, &word));
            v.text(&d.ids)
        };
        // After Chinese, where the model wrote no space: none.
        assert_eq!(put(vec![id("我"), id("用"), id("jason")], 2), "我用Jetson");
        // Where the model wrote one: kept.
        assert_eq!(put(vec![id("我"), id("用"), id("▁jason")], 2), "我用 Jetson");
        // English right before: apart.
        assert_eq!(put(vec![id("▁use"), id("我")], 1), "use Jetson");
    }

    #[test]
    fn says_english_in_any_case() {
        assert!(says("我用jetson", "Jetson"));
        assert!(says("八戒", "八戒"));
        assert!(!says("八界", "八戒"));
    }

    /// Scores where frame t's best token is `path[t]` (others far worse).
    fn scores(path: &[usize], vocabulary: usize) -> Vec<f32> {
        let mut logp = vec![-20.0; path.len() * vocabulary];
        for (t, &k) in path.iter().enumerate() {
            logp[t * vocabulary + k] = -0.01;
        }
        logp
    }

    #[test]
    fn viterbi_finds_the_frames_of_each_label() {
        let v = 6;
        let logp = scores(&[0, 2, 2, 0, 3, 0], v);
        let s = Full { logp: &logp, frames: 6, vocabulary: v };
        let (score, on) = viterbi(&s, 0, 6, 0, &[2, 3]).unwrap();
        assert!(score > -1.0);
        assert_eq!(on, vec![None, Some(0), Some(0), None, Some(1), None]);
        assert!(viterbi(&s, 0, 1, 0, &[2, 3]).is_none());
    }

    #[test]
    fn sdtw_finds_the_exemplar_and_tolerates_a_slower_say() {
        let dim = 3;
        let e = |x: [f32; 3]| unit(&x, 3);
        let a = e([1.0, 0.0, 0.0]);
        let b = e([0.0, 1.0, 0.0]);
        let c = e([0.0, 0.0, 1.0]);
        let ex: Vec<f32> = [&a, &b].iter().flat_map(|r| r.iter().copied()).collect();
        // c c a a b b c: the word said twice as slowly, frames 2..=5 (a path through any a and b costs nothing).
        let q: Vec<f32> = [&c, &c, &a, &a, &b, &b, &c].iter().flat_map(|r| r.iter().copied()).collect();
        let (cost, start) = sdtw(&ex, &q, dim);
        let end = cost.iter().enumerate().min_by(|x, y| x.1.total_cmp(y.1)).unwrap().0;
        assert!(cost[end] < 1e-5);
        assert!(end == 4 || end == 5, "ends on a b frame");
        assert!(start[end] == 2 || start[end] == 3);
    }

    /// Two "recordings" of 八戒: the model hears 八界 in one; the memory, knowing the other, writes 八戒.
    #[test]
    fn a_remembered_word_replaces_what_the_model_wrote() {
        let p = pieces();
        let v = p.len();
        let (ba, jie_right, jie_wrong) = (15, 16, 17);
        let dim = 4;
        let rows = |n: usize, seed: f32| -> Vec<f32> {
            unit(&(0..n * dim).map(|k| ((k as f32 + 1.0) * seed).sin()).collect::<Vec<_>>(), dim)
        };
        // Frames: blank, 八, 戒/界, blank; the encoder output of the word is the same both times.
        let word = rows(2, 0.7);
        let around = rows(1, 3.1);
        let enc: Vec<f32> = around.iter().chain(&word).chain(&around).copied().collect();

        let mut logp_wrong = scores(&[0, ba, jie_wrong, 0], v);
        // The model was torn: 戒 not far behind 界.
        logp_wrong[2 * v + jie_right] = -1.0;
        let logp_right = scores(&[0, ba, jie_right, 0], v);

        let mut study = Study::new(&p, &["八戒".to_string()], 0);
        study.add("a", "八戒", false, &logp_right, 4, v, &enc, dim, None).unwrap();
        study.add("b", "八戒", true, &logp_wrong, 4, v, &enc, dim, None).unwrap();
        study.add("c", "八戒", false, &logp_right, 4, v, &enc, dim, None).unwrap();
        let report = study.run(&Params::default(), &[]);
        // Said three times, the model right twice: that's too often right to remember.
        assert!(report.left_out.iter().any(|(w, r)| w == "八戒" && r == "right"));

        let mut study = Study::new(&p, &["八戒".to_string()], 0);
        study.add("a", "八戒", false, &logp_right, 4, v, &enc, dim, None).unwrap();
        study.add("b", "八戒", true, &logp_wrong, 4, v, &enc, dim, None).unwrap();
        study.add("c", "八戒", true, &logp_wrong, 4, v, &enc, dim, None).unwrap();
        let report = study.run(&Params::default(), &[]);
        assert_eq!((report.better, report.worse), (2, 0), "{report:?}");
        assert_eq!(report.right_before, 1);
        assert_eq!(report.right_after, 3);
        assert!(report.after < report.before);
        assert_eq!(report.changes[0].after, "八戒");

        // The chosen memory, saved and read back, does the same in the app.
        let mut memory = Memory::new(&p);
        memory.set(study.memory());
        let bytes = memory.to_bytes();
        let mut read = Memory::new(&p);
        read.from_bytes(&bytes).unwrap();
        assert_eq!(read.exemplars(), memory.exemplars());
        assert_eq!(read.words(), vec![("八戒".to_string(), 3)]);
        let (tokens, hints) = read.apply(&logp_wrong, 4, v, 0, &enc, dim, &[ba, jie_wrong], &Params::default());
        assert_eq!(read.vocab.text(&tokens), "八戒");
        assert!(hints.is_empty());

        // Rejected by the user: not used.
        let mut study2 = Study::new(&p, &["八戒".to_string()], 0);
        study2.add("a", "八戒", false, &logp_right, 4, v, &enc, dim, None).unwrap();
        study2.add("b", "八戒", true, &logp_wrong, 4, v, &enc, dim, None).unwrap();
        study2.add("c", "八戒", true, &logp_wrong, 4, v, &enc, dim, None).unwrap();
        let report = study2.run(&Params::default(), &["八戒".to_string()]);
        assert_eq!(report.changes.len(), 0);
        assert!(study2.memory().is_empty());

        // Dropping the fix forgets the word.
        read.retain(&[]);
        assert!(read.exemplars().is_empty());

        // Where the app already reads it right (its hotwords did), the memory adds nothing: compared with what the
        // app reads, not with the model's best reading.
        let mut study3 = Study::new(&p, &["八戒".to_string()], 0);
        for (id, logp) in [("a", &logp_right), ("b", &logp_wrong), ("c", &logp_wrong)] {
            study3.add(id, "八戒", true, logp, 4, v, &enc, dim, Some(&[ba, jie_right])).unwrap();
        }
        let report = study3.run(&Params::default(), &[]);
        assert_eq!((report.better, report.changes.len()), (0, 0), "{report:?}");
        assert!(report.left_out.iter().any(|(w, r)| w == "八戒" && r == "right"));

        // Nor where a learned text fix already makes it right.
        let mut study4 = Study::new(&p, &["八戒".to_string()], 0);
        let fix: crate::learned::Fix = serde_json::from_value(serde_json::json!({
            "id": "00000000-0000-0000-0000-000000000000", "heard": "八界", "meant": "八戒", "count": 2, "lastSeen": 0.0
        }))
        .unwrap();
        study4.set_fixes(vec![fix]);
        for (id, logp) in [("a", &logp_right), ("b", &logp_wrong), ("c", &logp_wrong)] {
            study4.add(id, "八戒", true, logp, 4, v, &enc, dim, None).unwrap();
        }
        let report = study4.run(&Params::default(), &[]);
        assert_eq!(report.better, 0, "{report:?}");
    }

    #[test]
    fn a_word_the_model_can_not_say_there_is_left_alone() {
        let p = pieces();
        let v = p.len();
        let dim = 2;
        let enc = unit(&[1.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0, 0.0], dim);
        let mut memory = Memory::new(&p);
        memory.set(vec![Exemplar { word: "八戒".into(), dim, frames: enc[2..6].to_vec() }]);
        // The model is sure it heard 我们 (戒 is nowhere near): no replacement, no hint.
        let logp = scores(&[0, 3, 4, 0], v);
        let (tokens, hints) = memory.apply(&logp, 4, v, 0, &enc, dim, &[3, 4], &Params::default());
        assert_eq!(tokens, vec![3, 4]);
        assert!(hints.is_empty());
    }

    #[test]
    fn a_less_close_match_is_a_hint() {
        let p = pieces();
        let v = p.len();
        let dim = 2;
        let word = unit(&[1.0, 0.0, 0.0, 1.0], dim);
        // Said a little differently: a cosine distance of 0.25 on each frame of the word.
        let heard = unit(&[-1.0, -1.0, 0.75, 0.6614, 0.6614, 0.75, -1.0, -1.0], dim);
        let mut memory = Memory::new(&p);
        memory.set(vec![Exemplar { word: "八戒".into(), dim, frames: word }]);
        let mut logp = scores(&[0, 15, 17, 0], v);
        logp[2 * v + 16] = -1.0;
        let (tokens, hints) = memory.apply(&logp, 4, v, 0, &heard, dim, &[15, 17], &Params::default());
        assert_eq!(tokens, vec![15, 17]);
        assert_eq!(hints, vec![Hint { heard: "八界".into(), word: "八戒".into() }]);
    }
}
