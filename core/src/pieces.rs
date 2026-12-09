//! Long recordings, read in pieces. SenseVoice reads a sentence or two at a time: given a long recording in one
//! go it drops whole stretches (30 s of speech came back as four words). So longer audio is cut at its quietest
//! moments into pieces of at most `MAX_PIECE` seconds. A cut most often falls mid-sentence, sometimes inside a
//! word: read on its own, a piece loses the syllables cut in half and ends with a full stop the speaker never
//! made. So each cut is also read on its own, `WINDOW` seconds each side, and its words within `AROUND` of the cut
//! replace the pieces' (reading the pieces themselves with more context made them worse in the middle). The
//! tokens are placed in time (`times`, by aligning them to the frames) and put together where two reads agree
//! (`stitch`).

pub const SAMPLE_RATE: usize = 16_000;
pub const MAX_PIECE: f64 = 12.0;
pub const MIN_PIECE: f64 = 6.0;
/// Around a cut: the window read on its own (seconds each side) and the part of it kept (seconds each side).
pub const WINDOW: f64 = 3.0;
pub const AROUND: f64 = 1.0;
/// Seconds of audio per frame of SenseVoice's output (10 ms filterbank frames, stacked 6 at a time).
pub const FRAME_SECONDS: f64 = 0.06;

/// One read: the samples to read (`start..end`), and which part of them is the piece's own, in seconds from
/// `start` (`keep_to` None: to the end).
#[derive(Clone, Debug, PartialEq)]
pub struct Piece {
    pub start: usize,
    pub end: usize,
    pub keep_from: f64,
    pub keep_to: Option<f64>,
}

/// Where to cut `samples`: at the quietest 20 ms (smoothed over 100 ms) between `MIN_PIECE` and `MAX_PIECE`
/// seconds into what is left, again and again. Each cut depends only on the audio before it, so while a
/// recording grows the cuts already made stay put.
pub fn cuts(samples: &[f32]) -> Vec<usize> {
    let frame = SAMPLE_RATE / 50;
    let (max_length, min_length) = ((MAX_PIECE * SAMPLE_RATE as f64) as usize, (MIN_PIECE * SAMPLE_RATE as f64) as usize);
    let mut cuts = Vec::new();
    let mut start = 0;
    while samples.len() - start > max_length {
        let mut best = start + max_length;
        let mut best_energy = f32::INFINITY;
        let mut at = start + min_length;
        while at + frame * 5 <= start + max_length {
            let energy: f32 = (at..at + frame * 5).step_by(4).map(|i| samples[i] * samples[i]).sum();
            if energy < best_energy {
                best_energy = energy;
                best = at + frame * 5 / 2;
            }
            at += frame;
        }
        cuts.push(best);
        start = best;
    }
    cuts
}

/// What to read of `samples`: each piece on its own as before, and around each cut a short window of its own,
/// which hears the word across the cut whole. A piece keeps its words up to `AROUND` seconds from a cut; the window
/// keeps the ones within `AROUND` of it. One read, all of it, for a short recording.
pub fn pieces(samples: &[f32]) -> Vec<Piece> {
    let rate = SAMPLE_RATE as f64;
    let (around, window) = ((AROUND * rate) as usize, (WINDOW * rate) as usize);
    let seconds = |n: usize| n as f64 / rate;
    let bounds: Vec<usize> = std::iter::once(0).chain(cuts(samples)).chain(std::iter::once(samples.len())).collect();
    let last = bounds.len() - 2;
    let mut reads = Vec::new();
    for (i, own) in bounds.windows(2).enumerate() {
        let (start, end) = (own[0], own[1]);
        reads.push(Piece {
            start,
            end,
            keep_from: if i > 0 { seconds(around.min(end - start)) } else { 0.0 },
            keep_to: (i < last).then(|| seconds((end - start).saturating_sub(around))),
        });
        if i < last {
            let (from, to) = (end.saturating_sub(window), (end + window).min(samples.len()));
            reads.push(Piece {
                start: from,
                end: to,
                keep_from: seconds(end.saturating_sub(around).max(from) - from),
                keep_to: Some(seconds((end + around).min(to) - from)),
            });
        }
    }
    reads
}

/// The frame where each of `tokens` is said: the most likely CTC path through `logp` (frames × vocabulary,
/// log-probabilities) that spells them, and the first frame of each token on it. None if no path does.
pub fn align(logp: &[f32], frames: usize, vocabulary: usize, blank: usize, tokens: &[usize]) -> Option<Vec<usize>> {
    if tokens.is_empty() {
        return Some(vec![]);
    }
    if frames == 0 || logp.len() < frames * vocabulary || tokens.iter().any(|&t| t >= vocabulary) || blank >= vocabulary {
        return None;
    }
    // States: blank, token 0, blank, token 1, …, blank.
    let states = 2 * tokens.len() + 1;
    let label = |s: usize| if s.is_multiple_of(2) { blank } else { tokens[s / 2] };
    let mut score = vec![f32::NEG_INFINITY; states];
    let mut from = vec![0u8; frames * states];
    score[0] = logp[blank];
    score[1] = logp[label(1)];
    for t in 1..frames {
        let row = &logp[t * vocabulary..(t + 1) * vocabulary];
        let mut next = vec![f32::NEG_INFINITY; states];
        for s in 0..states {
            let mut best = (score[s], 0u8);
            if s >= 1 && score[s - 1] > best.0 {
                best = (score[s - 1], 1);
            }
            // A token may follow the one before it straight away, unless it's the same token (CTC needs a blank).
            if s >= 2 && s % 2 == 1 && label(s) != label(s - 2) && score[s - 2] > best.0 {
                best = (score[s - 2], 2);
            }
            if best.0 > f32::NEG_INFINITY {
                next[s] = best.0 + row[label(s)];
                from[t * states + s] = best.1;
            }
        }
        score = next;
    }
    let mut s = if score[states - 1] >= score[states - 2] { states - 1 } else { states - 2 };
    if score[s] == f32::NEG_INFINITY {
        return None;
    }
    let mut first = vec![0; tokens.len()];
    for t in (0..frames).rev() {
        if s % 2 == 1 {
            first[s / 2] = t;
        }
        if t > 0 {
            s -= from[t * states + s] as usize;
        }
    }
    Some(first)
}

/// When each of `tokens` is said, in seconds into the piece (`align`, frame by frame).
pub fn times(logp: &[f32], frames: usize, vocabulary: usize, blank: usize, tokens: &[usize]) -> Option<Vec<f64>> {
    align(logp, frames, vocabulary, blank, tokens).map(|at| at.into_iter().map(|f| f as f64 * FRAME_SECONDS).collect())
}

/// A piece as read: where it starts (samples), its own part (seconds into it), its tokens and when each is said.
#[derive(Clone, Debug, Default, PartialEq, serde::Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Read {
    pub start: usize,
    pub keep_from: f64,
    pub keep_to: Option<f64>,
    pub tokens: Vec<usize>,
    pub times: Option<Vec<f64>>,
}

/// How far apart two pieces may place the same token and still mean the same one.
const SAME_TOKEN: f64 = 0.15;
/// How far from a cut to look for a token both pieces agree on.
const NEAR_CUT: f64 = 1.0;

/// The pieces' tokens as one. Around each cut both pieces heard the same audio, but each places a token a frame or
/// two differently, so cutting both at the same moment can keep a token twice or drop it. Instead the switch
/// happens at a token both heard at the same moment (the one nearest the cut): the first piece's tokens up to it,
/// the next one's after it. Where there is none, each piece keeps what it placed on its side of the cut.
pub fn stitch(pieces: &[Read]) -> Vec<usize> {
    let seconds = |n: usize| n as f64 / SAMPLE_RATE as f64;
    // Tokens with their times in the whole recording; a piece that couldn't be aligned is spread evenly over its part.
    let placed: Vec<Vec<(usize, f64)>> = pieces
        .iter()
        .map(|p| {
            let start = seconds(p.start);
            let times = p.times.clone().filter(|t| t.len() == p.tokens.len()).unwrap_or_else(|| {
                let (from, to) = (p.keep_from, p.keep_to.unwrap_or(p.keep_from + 1.0));
                (0..p.tokens.len()).map(|i| from + (to - from) * i as f64 / p.tokens.len().max(1) as f64).collect()
            });
            p.tokens.iter().copied().zip(times.into_iter().map(|t| start + t)).collect()
        })
        .collect();
    let mut out: Vec<(usize, f64)> = Vec::new();
    for (k, piece) in placed.iter().enumerate() {
        let own_from = seconds(pieces[k].start) + pieces[k].keep_from;
        if k == 0 {
            out.extend(piece.iter().copied().filter(|&(_, t)| t >= own_from));
        } else {
            let cut = own_from;
            // What the last piece kept from before the cut on (it may have kept past it: see below).
            let anchor = out
                .iter()
                .enumerate()
                .filter(|(_, (_, t))| (t - cut).abs() <= NEAR_CUT)
                .flat_map(|(i, &(token, t))| {
                    piece
                        .iter()
                        .enumerate()
                        .filter(move |&(_, &(other, u))| other == token && (u - t).abs() <= SAME_TOKEN)
                        .map(move |(j, &(_, u))| (i, j, ((t + u) / 2.0 - cut).abs()))
                })
                .min_by(|a, b| a.2.total_cmp(&b.2));
            match anchor {
                Some((i, j, _)) => {
                    out.truncate(i + 1);
                    out.extend(piece[j + 1..].iter().copied());
                }
                None => {
                    out.retain(|&(_, t)| t < cut);
                    out.extend(piece.iter().copied().filter(|&(_, t)| t >= cut));
                }
            }
        }
        // Keep this piece's tokens past its own end for now: the next piece decides where to switch.
        if let (Some(to), Some(_)) = (pieces[k].keep_to, placed.get(k + 1)) {
            let end = seconds(pieces[k].start) + to + NEAR_CUT;
            out.retain(|&(_, t)| t < end);
        }
    }
    out.into_iter().map(|(token, _)| token).collect()
}
