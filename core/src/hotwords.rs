//! Decodes SenseVoice's per-frame scores with a bias toward the user's own words: a CTC prefix beam search in
//! which a prefix that spells one of the hotwords gets a bonus per token, part of it while the word is under way
//! and all of it once the word is finished; a word that breaks off gives its part back. A word the model barely
//! heard can't win this way; one it was torn about (不许 or push?) can.
//!
//! When the best answer spells no hotword at all, the apps use the plain greedy answer, so the beam search by
//! itself never changes anything. Tuned on the user's own recordings: character errors went from 4.9% to 3.8% on
//! 294 recordings, 21 better and none worse; about 60 ms for a few seconds of speech.

use std::collections::{BTreeSet, HashMap, HashSet};

use crate::text;

pub const BONUS: f32 = 3.0;
pub const PARTIAL: f32 = 0.6;
pub const BEAM: usize = 16;
/// Candidate tokens per frame besides the hotwords' next pieces.
pub const TOP: usize = 6;
/// Log-probability below which a token isn't considered at all.
pub const FLOOR: f32 = -14.0;

const ROOT: usize = 0;

#[derive(Default)]
struct Node {
    next: HashMap<usize, usize>,
    end: bool,
    /// For a word that ends here: its bonus, and its bonus when it ran on from an English word.
    reward: f32,
    glued_reward: f32,
}

pub struct Decoder {
    nodes: Vec<Node>,
    /// Pieces that end in a Latin letter or digit, and pieces that start a word (▁).
    latin_end: HashSet<usize>,
    word_start: HashSet<usize>,
}

impl Decoder {
    /// `pieces`: the model's tokens. Each word goes in as every way of spelling it with the model's pieces (as it
    /// would be emitted inside a sentence, and lowercase too), so it matches however the model happens to split
    /// it. The bonus is per piece, but a word run on from an English word before it earns no more than its fewest
    /// pieces with a space: otherwise giving up the space in between was worth an extra piece, and "muse home
    /// link" with HomeLink came out as "mus|use|ho|me|link", run together. (After Chinese, English comes without
    /// the space; there it keeps its whole bonus.)
    pub fn new(words: &[String], pieces: &[String]) -> Decoder {
        let latin_end = (0..pieces.len())
            .filter(|&i| pieces[i].chars().last().is_some_and(|c| c.is_ascii_alphanumeric()))
            .collect();
        let word_start = (0..pieces.len()).filter(|&i| pieces[i].starts_with('▁')).collect();
        let mut index = HashMap::new();
        for (i, piece) in pieces.iter().enumerate() {
            if !piece.starts_with('<') {
                index.entry(piece.clone()).or_insert(i);
            }
        }
        let longest = pieces.iter().map(|p| text::length(p)).max().unwrap_or(1);
        let mut decoder = Decoder { nodes: vec![Node::default()], latin_end, word_start };
        let all: BTreeSet<String> = words.iter().flat_map(|w| [w.clone(), w.to_lowercase()]).collect();
        for word in &all {
            let spaced = spellings(&text::chars(&format!("▁{word}")), &index, longest, 12);
            let cap = spaced.iter().map(Vec::len).min().unwrap_or(usize::MAX);
            for spelling in &spaced {
                let reward = BONUS * spelling.len() as f32;
                decoder.add(spelling, reward, reward);
            }
            for spelling in spellings(&text::chars(word), &index, longest, 12) {
                decoder.add(&spelling, BONUS * spelling.len() as f32, BONUS * spelling.len().min(cap) as f32);
            }
        }
        decoder
    }

    pub fn is_empty(&self) -> bool {
        self.nodes[ROOT].next.is_empty()
    }

    fn add(&mut self, ids: &[usize], reward: f32, glued: f32) {
        let mut node = ROOT;
        for &id in ids {
            node = match self.nodes[node].next.get(&id) {
                Some(&child) => child,
                None => {
                    self.nodes.push(Node::default());
                    let child = self.nodes.len() - 1;
                    self.nodes[node].next.insert(id, child);
                    child
                }
            };
        }
        let end = &mut self.nodes[node];
        end.end = true;
        end.reward = end.reward.max(reward);
        end.glued_reward = end.glued_reward.max(glued);
    }

    /// The context after `token` (following `previous`): where in a word it is, the bonus still pending, whether
    /// the word ran on from an English one, and the score change.
    fn step(&self, node: usize, pending: f32, glued: bool, token: usize, previous: Option<usize>) -> (usize, f32, bool, f32) {
        let (mut node, mut change, mut glued) = (node, 0.0, glued);
        if !self.nodes[node].next.contains_key(&token) {
            change = -pending; // the partial word broke off
            node = ROOT;
            if !self.nodes[ROOT].next.contains_key(&token) {
                return (ROOT, 0.0, false, change);
            }
        }
        if node == ROOT {
            glued = previous.is_some_and(|p| self.latin_end.contains(&p)) && !self.word_start.contains(&token);
        }
        let child = self.nodes[node].next[&token];
        let held = if node == ROOT { 0.0 } else { pending };
        let c = &self.nodes[child];
        if c.end {
            let whole = if glued { c.glued_reward } else { c.reward };
            return (if c.next.is_empty() { ROOT } else { child }, 0.0, false, change + whole - held);
        }
        let part = BONUS * PARTIAL;
        (child, held + part, glued, change + part)
    }

    /// The tokens of the best answer, or None when it spells no hotword (use greedy decoding then). `logp`: one row
    /// of `vocabulary` log-probabilities per frame.
    pub fn decode(&self, logp: &[f32], frames: usize, vocabulary: usize, blank: usize) -> Option<Vec<usize>> {
        if self.is_empty() || frames == 0 || logp.len() < frames * vocabulary {
            return None;
        }
        let root_tokens: Vec<usize> = self.nodes[ROOT].next.keys().copied().collect();
        let mut beams: Vec<(Vec<usize>, Beam)> =
            vec![(vec![], Beam { blank: 0.0, token: f32::NEG_INFINITY, node: ROOT, pending: 0.0, glued: false, context: 0.0 })];
        for t in 0..frames {
            let row = &logp[t * vocabulary..(t + 1) * vocabulary];
            let mut candidates: BTreeSet<usize> = top_indices(row, TOP).into_iter().collect();
            candidates.extend(&root_tokens);
            for (_, beam) in &beams {
                candidates.extend(self.nodes[beam.node].next.keys());
            }
            candidates.remove(&blank);
            let mut next: HashMap<Vec<usize>, Beam> = HashMap::new();
            for (prefix, beam) in &beams {
                let total = beam.total();
                next.entry(prefix.clone())
                    .and_modify(|same| same.blank = log_add(same.blank, total + row[blank]))
                    .or_insert(Beam { blank: total + row[blank], token: f32::NEG_INFINITY, ..*beam });
                let last = prefix.last().copied();
                for &c in &candidates {
                    let p = row[c];
                    // Too unlikely to be said here: even a whole word's bonus wouldn't carry it.
                    if p < FLOOR {
                        continue;
                    }
                    let score = if Some(c) == last {
                        // The same token going on, or (after a blank) the token again.
                        let same = next.get_mut(prefix).expect("added above");
                        same.token = log_add(same.token, beam.token + p);
                        beam.blank + p
                    } else {
                        total + p
                    };
                    let mut longer = prefix.clone();
                    longer.push(c);
                    match next.get_mut(&longer) {
                        Some(existing) => existing.token = log_add(existing.token, score),
                        None => {
                            let (node, pending, glued, change) = self.step(beam.node, beam.pending, beam.glued, c, last);
                            next.insert(longer, Beam { blank: f32::NEG_INFINITY, token: score, node, pending, glued, context: beam.context + change });
                        }
                    }
                }
            }
            let mut ranked: Vec<(Vec<usize>, Beam)> = next.into_iter().collect();
            ranked.sort_by(|a, b| b.1.ranking().total_cmp(&a.1.ranking()).then_with(|| a.0.cmp(&b.0)));
            ranked.truncate(BEAM);
            beams = ranked;
        }
        // An unfinished word gives its part back.
        let (prefix, best) = beams
            .into_iter()
            .max_by(|a, b| (a.1.ranking() - a.1.pending).total_cmp(&(b.1.ranking() - b.1.pending)).then_with(|| b.0.cmp(&a.0)))?;
        (best.context - best.pending > 0.0).then_some(prefix)
    }
}

#[derive(Clone, Copy)]
struct Beam {
    /// log P(prefix), ending in blank.
    blank: f32,
    /// log P(prefix), ending in its last token.
    token: f32,
    node: usize,
    pending: f32,
    glued: bool,
    context: f32,
}

impl Beam {
    fn total(&self) -> f32 {
        log_add(self.blank, self.token)
    }

    fn ranking(&self) -> f32 {
        self.total() + self.context
    }
}

fn log_add(a: f32, b: f32) -> f32 {
    if a == f32::NEG_INFINITY {
        return b;
    }
    if b == f32::NEG_INFINITY {
        return a;
    }
    let m = a.max(b);
    m + ((a - m).exp() + (b - m).exp()).ln()
}

/// The `k` highest scores' indices, highest first (the earlier one first among equals).
fn top_indices(row: &[f32], k: usize) -> Vec<usize> {
    let mut best: Vec<(usize, f32)> = Vec::with_capacity(k + 1);
    for (i, &p) in row.iter().enumerate() {
        if best.len() < k || p > best[best.len() - 1].1 {
            let at = best.iter().position(|&(_, q)| p > q).unwrap_or(best.len());
            best.insert(at, (i, p));
            if best.len() > k {
                best.pop();
            }
        }
    }
    best.into_iter().map(|(i, _)| i).collect()
}

/// Ways to write `chars` as a sequence of pieces, the fewest pieces first (and at most one more), at most `limit`.
pub fn spellings(chars: &[&str], index: &HashMap<String, usize>, longest: usize, limit: usize) -> Vec<Vec<usize>> {
    // fewest[i]: fewest pieces for chars[i..]; then walk the choices that stay within one of it.
    const NONE: usize = usize::MAX / 2;
    let n = chars.len();
    let piece = |i: usize, j: usize| index.get(&chars[i..j].concat()).copied();
    let mut fewest = vec![NONE; n + 1];
    fewest[n] = 0;
    for i in (0..n).rev() {
        for j in i + 1..=n.min(i + longest) {
            if piece(i, j).is_some() {
                fewest[i] = fewest[i].min(1 + fewest[j]);
            }
        }
    }
    if fewest[0] >= NONE {
        return vec![];
    }
    let budget = fewest[0] + 1;
    let mut out = Vec::new();
    fn walk(i: usize, path: &mut Vec<usize>, out: &mut Vec<Vec<usize>>, ctx: &Walk) {
        if out.len() >= ctx.limit {
            return;
        }
        if i == ctx.n {
            out.push(path.clone());
            return;
        }
        for j in i + 1..=ctx.n.min(i + ctx.longest) {
            let Some(id) = (ctx.piece)(i, j) else { continue };
            if path.len() + 1 + ctx.fewest[j] > ctx.budget {
                continue;
            }
            path.push(id);
            walk(j, path, out, ctx);
            path.pop();
        }
    }
    struct Walk<'a> {
        n: usize,
        longest: usize,
        limit: usize,
        budget: usize,
        fewest: &'a [usize],
        piece: &'a dyn Fn(usize, usize) -> Option<usize>,
    }
    walk(0, &mut Vec::new(), &mut out, &Walk { n, longest, limit, budget, fewest: &fewest, piece: &piece });
    out.sort_by_key(Vec::len);
    out
}
