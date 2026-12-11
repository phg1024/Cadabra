"""Whole-word memory on the app's training samples, at the size they have grown to (word_memory.py's
`--training`, made fast enough for a thousand recordings and with the word list cleaned).

The words: the core of each learned fix (the app's own `fixCore`, through the shared core library), kept
only if the speech decoder could favour it (`hotwordUsable`) and the model doesn't already write it right
most of the time it is said (an everyday word the user once fixed, like 这个, is no word to remember).

The references: what the user ended up with (samples labelled unchanged or edited; a text the correction
model changed and the user left alone is skipped, as in word_memory.py).

Every recording is matched once against every exemplar from the other recordings (leave-one-out); the
thresholds are then tried on those matches. Encoder output is cached (CADABRA_WM_CACHE).

    python word_memory_training.py [--min-said 2] [--jobs 16]
"""
import argparse
import ctypes
import json
import os
import re
import sys
from collections import Counter, defaultdict
import multiprocessing
from multiprocessing import Pool
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).parent))
from knn_ctc import cer, normalize
from sensevoice import MODEL_DIR, SenseVoice, load_wav
from word_memory import Decoded, replace, sdtw, unit, viterbi

SUPPORT = Path.home() / "Library/Application Support/Cadabra"
CORE = Path(__file__).resolve().parents[2] / "core/target/release/libcadabra_core.dylib"
TAUS = (0.15, 0.2, 0.25, 0.3)
DELTAS = (1.0, np.inf)


class Core:
    """The shared core's text ops, as the apps call them."""

    def __init__(self):
        self.lib = ctypes.CDLL(str(CORE))
        self.lib.cadabra_text.restype = ctypes.c_void_p
        self.lib.cadabra_text.argtypes = [ctypes.c_char_p]
        self.lib.cadabra_free_string.argtypes = [ctypes.c_void_p]

    def text(self, request: dict):
        p = self.lib.cadabra_text(json.dumps(request).encode())
        answer = json.loads(ctypes.string_at(p).decode())
        self.lib.cadabra_free_string(p)
        if "error" in answer:
            raise ValueError(answer["error"])
        return answer["result"]


def found_in(word: str, text: str) -> bool:
    return re.search(re.escape(word), text, re.I if word.isascii() else 0) is not None


G = {}


def match(i: int):
    """Every exemplar from the other recordings against recording i: (cost, word, start, end), up to the loosest threshold."""
    d = G["data"][i]
    out = []
    for j, w, ex in G["exemplars"]:
        if j == i or len(ex) > 2 * len(d["enc"]):
            continue
        cost, start = sdtw(ex, d["enc"])
        end = int(cost.argmin())
        if cost[end] <= max(TAUS):
            out.append((float(cost[end]), w, int(start[end]), end))
    return out


def match_other(k: int):
    logp, enc = G["others"][k]
    out = []
    for _, w, ex in G["exemplars"]:
        cost, start = sdtw(ex, enc)
        end = int(cost.argmin())
        if cost[end] <= max(TAUS):
            out.append((float(cost[end]), w, int(start[end]), end))
    return out


def decode(sv, logp, found, tau, delta, log=None) -> str:
    out = Decoded(sv, logp)
    taken = np.zeros(len(logp), bool)
    for c, w, s, e in sorted(found):
        if c > tau or taken[s:e + 1].any():
            continue
        lo, hi = max(s - 2, 0), min(e + 3, len(logp))
        word, _ = viterbi(logp[lo:hi], sv.tokenize(w))
        gap = (logp[lo:hi].max(-1).sum() - word) / (hi - lo)
        if gap <= delta and out.replace(s, e, sv.tokenize(w)):
            taken[s:e + 1] = True
            if log is not None:
                log.append(f"{w} (dtw {c:.2f}, gap {gap:.2f})")
    return out.text()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-said", type=int, default=1, help="keep words said in at least this many recordings")
    ap.add_argument("--right-share", type=float, default=0.5,
                    help="drop words the model already writes right in at least this share of the recordings they are said in")
    ap.add_argument("--jobs", type=int, default=max(os.cpu_count() - 2, 1))
    ap.add_argument("--show", type=float, default=0.2, help="list the changes at this threshold")
    args = ap.parse_args()
    multiprocessing.set_start_method("fork")   # the workers share the encoder output (G) instead of pickling it

    core = Core()
    sv = SenseVoice()
    cache = Path(os.environ.get("CADABRA_WM_CACHE", "/tmp/cadabra-wm-cache"))
    cache.mkdir(parents=True, exist_ok=True)

    fixes = json.loads((SUPPORT / "learned.json").read_text())
    learned = [(f["heard"], f["meant"]) for f in fixes]
    # The app applies a fix by itself only once it was made twice; the rest are hints for the correction model.
    sure = {(f["heard"], f["meant"]) for f in fixes if f.get("count", 1) >= 2}
    samples = [s for s in json.loads((SUPPORT / "Training/samples.json").read_text()) if s["label"] != "modelChanged"]
    data = []
    for n, s in enumerate(samples):
        f = cache / f"{s['id']}.npz"
        if f.exists():
            z = np.load(f)
            logp, enc = z["logp"], z["enc"]
        else:
            logp, enc = sv.run(load_wav(SUPPORT / "Training" / s["audio"]))
            np.savez(f, logp=logp, enc=enc)
        data.append(dict(name=s["date"], label=s["label"], logp=logp, enc=unit(enc), base=sv.text(sv.greedy(logp)),
                         ref=s["text"], fixes={p for p in learned if p[0] in s["recognized"] and p[1] in s["text"]}))
        if n % 200 == 0:
            print(f"encoded {n}/{len(samples)}", file=sys.stderr)

    # The words: each fix's core, usable as a hotword, said often enough, and not one the model already gets right.
    cores = Counter()
    for heard, meant in learned:
        _, m = core.text({"op": "fixCore", "heard": heard, "meant": meant})
        if core.text({"op": "hotwordUsable", "word": m}):
            cores[m] += 1
    words, dropped = [], []
    for w in sorted(cores):
        said = [d for d in data if found_in(w, d["ref"])]
        right = sum(found_in(w, d["base"]) for d in said)
        if len(said) < args.min_said:
            dropped.append((w, "said too seldom", len(said), right))
        elif said and right / len(said) >= args.right_share:
            dropped.append((w, "model writes it right", len(said), right))
        else:
            words.append(w)
    print(f"{len(learned)} learned fixes, {len(cores)} usable cores, {len(words)} words kept; dropped "
          f"{sum(r == 'model writes it right' for _, r, _, _ in dropped)} the model writes right, "
          f"{sum(r == 'said too seldom' for _, r, _, _ in dropped)} said too seldom")

    exemplars = []
    for i, d in enumerate(data):
        ids = sv.tokenize(d["ref"])
        _, owner = viterbi(d["logp"], ids)
        if owner is None:
            continue
        pieces = [sv.pieces[k].replace("▁", " ") for k in ids]
        offsets = np.cumsum([0] + [len(p) for p in pieces])
        flat = "".join(pieces)
        for w in words:
            for m in re.finditer(re.escape(w), flat, flags=re.I if w.isascii() else 0):
                a = int(np.searchsorted(offsets, m.start(), "right") - 1)
                b = int(np.searchsorted(offsets, m.end(), "left"))
                frames = np.nonzero((owner >= a) & (owner < b))[0]
                if len(frames):
                    exemplars.append((i, w, d["enc"][max(frames[0] - 1, 0):frames[-1] + 2]))
    per_word = Counter(w for _, w, _ in exemplars)
    print(f"{len(data)} recordings ({sum(d['label'] == 'edited' for d in data)} edited), {len(exemplars)} exemplars")

    others = []
    for p in sorted((MODEL_DIR / "test_wavs").glob("*.wav")):
        logp, enc = sv.run(load_wav(p))
        others.append((logp, unit(enc)))

    G.update(data=data, exemplars=exemplars, others=others)
    with Pool(args.jobs) as pool:
        found = pool.map(match, range(len(data)), chunksize=4)
        found_others = pool.map(match_other, range(len(others)))

    total = sum(len(normalize(d["ref"])) for d in data)
    targets = [(i, w) for i, d in enumerate(data) for w in words if found_in(w, d["ref"])]
    text_fixes = [replace(d["base"], set().union(*(o["fixes"] for j, o in enumerate(data) if j != i)))
                  for i, d in enumerate(data)]
    base_err = [cer(d["base"], d["ref"])[0] for d in data]

    def report(name, outs):
        err = [cer(o, d["ref"])[0] for o, d in zip(outs, data)]
        right = sum(found_in(w, outs[i]) for i, w in targets)
        worse = sum(e > b for e, b in zip(err, base_err))
        better = sum(e < b for e, b in zip(err, base_err))
        print(f"{name:34s} CER {sum(err) / total:.3%}  words right {right}/{len(targets)}  better {better}  worse {worse}")
        return sum(err)

    print()
    report("model", [d["base"] for d in data])
    report("text fixes, all learned", text_fixes)
    report("text fixes the app applies", [replace(d["base"], {p for p in sure if p in set().union(*(o["fixes"] for j, o in enumerate(data) if j != i))})
                                          for i, d in enumerate(data)])
    best = None
    for tau in TAUS:
        for delta in DELTAS:
            outs = [decode(sv, d["logp"], found[i], tau, delta) for i, d in enumerate(data)]
            err = report(f"memory dtw≤{tau} gap≤{delta}", outs)
            changed = sum(sv.text(sv.greedy(lp)) != decode(sv, lp, found_others[k], tau, delta) for k, (lp, _) in enumerate(others))
            print(f"{'':34s} other speakers changed {changed}/{len(others)}")
            if best is None or err < best[0]:
                best = (err, tau, delta)

    print(f"\nwords kept ({len(words)}), with how many recordings say each and how many the model gets right:")
    for w in words:
        said = [d for d in data if found_in(w, d["ref"])]
        print(f"  {w}: said {len(said)}, model right {sum(found_in(w, d['base']) for d in said)}, exemplars {per_word[w]}")

    for tau, delta in sorted({(args.show, 1.0), (best[1], best[2])}):
        print(f"\nchanges at dtw≤{tau} gap≤{delta}:")
        for i, d in enumerate(data):
            log = []
            out = decode(sv, d["logp"], found[i], tau, delta, log)
            if out != d["base"]:
                e0, e1 = cer(d["base"], d["ref"])[0], cer(out, d["ref"])[0]
                verdict = "better" if e1 < e0 else "WORSE" if e1 > e0 else "same"
                print(f"[{verdict}] {d['name']}  {'; '.join(log)}\n  model : {d['base']}\n  memory: {out}\n  ref   : {d['ref']}")


if __name__ == "__main__":
    main()
