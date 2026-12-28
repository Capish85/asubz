"""Cue-aware translation with NLLB-200 (CTranslate2, no torch).

Cues are grouped into sentence units so mid-sentence cue splits don't hurt quality, translated as a unit, then the
translated words are redistributed over the original cues (timing is never changed).
"""
from __future__ import annotations
import re
import sentencepiece as spm
import ctranslate2
from huggingface_hub import snapshot_download
from .cues import Cue, _wrap, _fits, MAX_CHARS_LINE, MAX_CPS, MAX_DUR, MIN_DUR, GAP

REPO = "JustFrederik/nllb-200-distilled-1.3B-ct2-int8"
NLLB = {"en": "eng_Latn", "sv": "swe_Latn", "es": "spa_Latn", "no": "nob_Latn", "da": "dan_Latn", "fi": "fin_Latn",
        "de": "deu_Latn", "fr": "fra_Latn", "nl": "nld_Latn", "it": "ita_Latn"}
_END = (".", "?", "!", "…", '"', "”")

_tr = _sp = None
def _load(device: str):
    global _tr, _sp
    if _tr is None:
        p = snapshot_download(REPO)
        _tr = ctranslate2.Translator(p, device=device, compute_type="int8_float16" if device == "cuda" else "int8")
        _sp = spm.SentencePieceProcessor(model_file=f"{p}/sentencepiece.bpe.model")
    return _tr, _sp

def unload():
    global _tr, _sp
    _tr = _sp = None

def _continues(cues: list[Cue], i: int) -> bool:
    """CueTranslator.Continues: "I was going to..." / "...the store" (or a next line in lower case) is one sentence (run 177)."""
    if i + 1 >= len(cues): return False
    a, b = cues[i].text.replace("\n", " ").rstrip(), cues[i + 1].text.lstrip()
    return a.endswith(("...", "…")) and (b.startswith(("...", "…")) or (b[:1].islower()))

def _units(cues: list[Cue]) -> list[list[int]]:
    units, cur = [], []
    for i, c in enumerate(cues):
        cur.append(i)
        flat = c.text.replace("\n", " ").rstrip()
        gap = cues[i + 1].start - c.end if i + 1 < len(cues) else 99
        if (flat.endswith(_END) and not _continues(cues, i)) or gap > 1.5 or len(cur) >= 4:
            units.append(cur); cur = []
    if cur: units.append(cur)
    return units

def _balanced(words: list[str], weights: list[int]) -> list[str] | None:
    """Like CueTranslator.Balanced: parts that follow the English cues' lengths in characters and fit two lines of
    MAX_CHARS_LINE wherever the text allows. None for a unit too long to search."""
    k, n, cap = len(weights), len(words), 40
    if n > k * cap or n > 400: return None
    pre = [0]
    for w in words: pre.append(pre[-1] + len(w))
    def ln(a, b): return pre[b] - pre[a] + (b - a - 1)
    def line(a, b):
        whole = ln(a, b)
        if whole <= MAX_CHARS_LINE: return whole
        return min([whole] + [max(ln(a, i), ln(i, b)) for i in range(a + 1, b)])
    chars, tw = ln(0, n), sum(weights)
    target = [chars * w / tw for w in weights]
    def cost(j, a, b):
        dev = (ln(a, b) - target[j]) / max(target[j], 12)
        over = line(a, b) - MAX_CHARS_LINE
        pause = 0 if b == n or words[b - 1][-1] in ",.;:?!…" else 0.05   # a cue ends best at a pause
        return dev * dev + pause + (100 + 10.0 * over if over > 0 else 0)
    inf = float("inf")
    dp = [[inf] * (n + 1) for _ in range(k + 1)]; frm = [[0] * (n + 1) for _ in range(k + 1)]
    dp[0][0] = 0
    for j in range(1, k + 1):
        for b in range(j, n - (k - j) + 1):
            for a in range(max(j - 1, b - cap), b):
                if dp[j - 1][a] == inf: continue
                c = dp[j - 1][a] + cost(j - 1, a, b)
                if c < dp[j][b]: dp[j][b] = c; frm[j][b] = a
    if dp[k][n] == inf: return None
    parts, b = [""] * k, n
    for j in range(k, 0, -1):
        a = frm[j][b]; parts[j - 1] = " ".join(words[a:b]); b = a
    return parts

def _split(text: str, weights: list[int]) -> list[str]:
    words = text.split()
    if len(weights) == 1 or len(words) <= len(weights):
        if len(weights) == 1: return [text]
        out = words[:len(weights)-1] + [" ".join(words[len(weights)-1:])]
        return out + [""] * (len(weights) - len(out))
    best = _balanced(words, weights)
    if best is not None: return best
    total, parts, pos, acc = sum(weights), [], 0, 0
    for k, w in enumerate(weights[:-1]):
        acc += w
        end = max(pos + 1, min(round(len(words) * acc / total), len(words) - (len(weights) - 1 - k)))
        parts.append(" ".join(words[pos:end])); pos = end
    parts.append(" ".join(words[pos:]))
    return parts

# Guards around the model, in step with OpusMtTranslator in the plugin: sound-only lines are kept as they are (MT models
# invent sentences for "Hmm." or "♪ ♪"), each dialogue turn of a "- Where? - Here." line is translated on its own (the
# second turn got lost), and an invented leading dash or extra " - " turn is trimmed when the English has none.
_INTERJECTION = re.compile(r"^(h+m+|m+|m+-?h+m+|u+h+-?h+u+h+|u+h+|u+m+|a+h*|a+r+g+h*|h+a+|(ha)+|(ha-)+ha|l+a+|o+w+|e+r+m*|"
                           r"h+e+h+|t+s+k+|p+f+t*|g+r+r*|y+a+h+)$", re.I)
_TURN = re.compile(r"\s+-\s+")
_LEAD = re.compile(r"^-\s*")

def non_speech(text: str) -> bool:
    if not any(c.isalpha() for c in text): return True
    words = [w.strip(".,!?…-\"“”'()[]") for w in text.split()]
    return all(not any(c.isalpha() for c in w) or _INTERJECTION.match(w) for w in words if w)

_ABBREVIATIONS = {"mr", "mrs", "ms", "dr", "st", "jr", "sr", "prof", "vs", "lt", "sgt", "capt", "col", "gen", "mt", "ft", "etc", "approx"}

def _ends_sentence(token: str) -> bool:
    core = token.rstrip("\"”')")
    if core.endswith(("?", "!", "…")): return True
    if not core.endswith("."): return False
    w = core.rstrip(".").lstrip("\"“'(")
    if w.lower() in _ABBREVIATIONS: return False
    return not (w and all(len(s) == 1 and s.isalpha() for s in w.split(".")))   # initials

def _starts_sentence(token: str) -> bool:
    t = token.lstrip("\"“'(¿¡")
    return bool(t) and (t[0].isupper() or t[0].isdigit())

def sentences(text: str) -> list[str]:
    """Like OpusMtTranslator.Sentences: a passage of several sentences lost one in translation, so each goes alone."""
    toks = text.split(); res: list[str] = []; start = 0
    for i in range(len(toks) - 1):
        if _ends_sentence(toks[i]) and _starts_sentence(toks[i + 1]):
            res.append(" ".join(toks[start:i + 1])); start = i + 1
    if start < len(toks): res.append(" ".join(toks[start:]))
    return res

def turns(text: str) -> list[str]:
    t = text.strip()
    if not t.startswith("-"): return [t]
    return [x for x in _TURN.split(_LEAD.sub("", t)) if x]

def clean(output: str, source: str = "") -> str:
    o = _LEAD.sub("", output.strip())
    if _TURN.search(source): return o
    m = _TURN.search(o)
    return (o[:m.start()] if m and m.start() > 0 else o).strip()

def _words(text: str) -> list[str]:
    return re.findall(r"[\w']+[^\w']*", text)

def _key(token: str) -> str:
    return "".join(ch for ch in token if ch.isalnum() or ch == "'").lower()

def _longest_run(keys: list[str], n: int) -> int:
    best = 1
    for i in range(len(keys) - n + 1):
        k = 1
        while i + (k + 1) * n <= len(keys) and keys[i + k * n:i + (k + 1) * n] == keys[i:i + n]: k += 1
        best = max(best, k)
    return best

def tame(output: str, source: str) -> str:
    """Like OpusMtTranslator.Tame: cut back-to-back repeats to the English's count (one more, and three, are always fine); give the English
    back for a copied source with invented text after it, or an output far longer than the source."""
    src = source.strip()
    src_keys = [_key(t) for t in _words(src)]
    tokens = _words(output)
    prefix = output[:output.index(tokens[0])] if tokens else output
    cut = False
    for n in (1, 2, 3):
        cap = max(3, _longest_run(src_keys, n) + 1)
        keys = [_key(t) for t in tokens]
        i = 0
        while i + n <= len(tokens):
            k = 1
            while i + (k + 1) * n <= len(keys) and keys[i + k * n:i + (k + 1) * n] == keys[i:i + n]: k += 1
            if k > cap:
                del tokens[i + cap * n:i + k * n]; del keys[i + cap * n:i + k * n]; cut = True
            i += 1
    o = (prefix + "".join(tokens)).strip().rstrip(",").strip() if cut else output.strip()
    core = src.rstrip(".!?…, ")
    if len(core) >= 4 and len(o) > len(src) + 3 and o.lower().startswith(core.lower()): return src
    if len(o) > 2.5 * len(src) + 20: return src
    return o

def _clause(translated: str, source: str, inner: bool) -> str:
    t = (translated or "").strip().rstrip(".,")
    if not inner or len(t) < 2 or not t[0].isupper(): return t
    w = _words(source); first = re.sub(r"[^\w']+$", "", w[0]) if w else ""
    name = bool(first) and first[0].isupper() and first != "I" and not first.startswith("I'")
    return t if name else t[0].lower() + t[1:]

def retry_dropped(segs: list[str], out: list[str], translate) -> None:
    """Like OpusMtTranslator.RetryDropped: a segment of 8+ words that came back with under 45% of its words is translated
    again clause by clause (split at commas, clauses of 3+ words); kept when it holds more of the text."""
    redo = []; clauses: list[str] = []
    for k, seg in enumerate(segs):
        n = len(_words(seg))
        if n < 8 or len(_words(out[k] or "")) >= 0.45 * n or not re.search(r",\s", seg): continue
        parts: list[str] = []
        for piece in (x.strip().rstrip(",") for x in re.split(r",\s+", seg)):   # "10,000" stays whole (run 75)
            if not piece: continue
            if parts and (len(_words(piece)) < 3 or len(_words(parts[-1])) < 3): parts[-1] += ", " + piece
            else: parts.append(piece)
        if len(parts) < 2: continue
        redo.append((k, len(clauses), len(parts))); clauses += parts
    if not redo: return
    again = translate(clauses)
    for k, a, n in redo:
        joined = ", ".join(x for x in (_clause(again[c], clauses[c], c > a) for c in range(a, a + n)) if x)
        if not joined: continue
        t = segs[k].rstrip(); end = t[-1] if t and t[-1] in ".?!…" else ""
        if len(_words(joined)) > len(_words(out[k] or "")): out[k] = joined + end

def guarded(texts: list[str], translate) -> list[str]:
    """Like OpusMtTranslator.Guarded: `translate` maps a list of texts to a list of translations."""
    res: list[str] = [""] * len(texts); segs: list[str] = []; owner = []
    for i, t in enumerate(texts):
        if not t.strip(): continue
        if non_speech(t): res[i] = t.strip(); continue
        spans = []
        for turn in turns(t):
            ss = sentences(turn); spans.append((len(segs), len(ss))); segs += ss
        owner.append((i, spans))
    out = list(translate(segs)) if segs else []
    retry_dropped(segs, out, translate)
    for i, spans in owner:
        parts = [" ".join(p for p in (segs[k] if non_speech(segs[k]) else tame(clean(out[k], segs[k]), segs[k])
                                      for k in range(a, a + n)) if p) for a, n in spans]
        parts = [p or "…" for p in parts]
        res[i] = parts[0] if len(spans) == 1 and not texts[i].lstrip().startswith("-") else " ".join("- " + p for p in parts)
    return res

def _is_marked(text: str) -> bool:
    """Lyrics.IsMarked: starts with ♪, ♫ or "#" and a space (run 168; "#1 fan" is not a song)."""
    t = text.lstrip()
    return t.startswith(("♪", "♫")) or (t.startswith("#") and (len(t) == 1 or t[1].isspace()))

def _strip_notes(text: str) -> str:
    """Lyrics.Strip: the text without ♪, and # at a line's ends ("We're #1" keeps it, run 231), or the text itself
    when nothing else is left."""
    t = " ".join(l.strip().strip("#") for l in text.replace("♪", " ").replace("♫", " ").split("\n"))
    flat = " ".join(t.split())
    return flat or text

def translate_cues(cues: list[Cue], src: str, tgt: str, device: str = "cuda", translate=None) -> list[Cue]:
    """`translate` (texts -> translations) replaces the NLLB model, for tests."""
    if src == tgt: return cues
    if translate is None:
        tr, sp = _load(device)
        def translate(texts):
            toks = [[NLLB[src]] + sp.encode(t, out_type=str) + ["</s>"] for t in texts]
            res = tr.translate_batch(toks, target_prefix=[[NLLB[tgt]]] * len(toks), beam_size=5,
                                     max_decoding_length=256, repetition_penalty=1.1, no_repeat_ngram_size=4)
            return [sp.decode(r.hypotheses[0][1:]) for r in res]
    # lines at the top ("{\an8}") and wholly in italics come from the plugin (run 175; Placement and Italics there):
    # translated without the tags, apart from other lines, and tagged again
    top = [_is_top(c.text) for c in cues]
    cues = [Cue(c.start, c.end, _strip_top(c.text)) if t else c for c, t in zip(cues, top)]
    italic = [_is_italic(c.text) for c in cues]
    cues = [Cue(c.start, c.end, c.text.strip()[3:-4].strip()) if it else c for c, it in zip(cues, italic)]
    # lyrics ("♪ ... ♪") are translated without the marks, apart from spoken lines, and marked again (CueTranslator)
    original = cues
    sung = [_is_marked(c.text) and _strip_notes(c.text) != c.text for c in original]
    cues = [Cue(c.start, c.end, _strip_notes(c.text)) if s else c for c, s in zip(original, sung)]
    # a line with speaker dashes is a unit of its own: shared with its neighbour, the dashes landed anywhere (run 215)
    turns = [any(l.lstrip().startswith("- ") for l in c.text.split("\n")) for c in cues]
    units = []
    for u in _units(cues):
        for p, i in enumerate(u):
            if p == 0 or turns[i] or turns[u[p - 1]] or sung[i] != sung[u[p - 1]] or italic[i] != italic[u[p - 1]] or top[i] != top[u[p - 1]]: units.append([i])
            else: units[-1].append(i)
    texts = [" ".join(cues[i].text.replace("\n", " ") for i in u) for u in units]
    hyps = guarded(texts, translate)
    out = list(cues)
    for u, hyp in zip(units, hyps):
        for i, part in zip(u, _split(hyp, [len(cues[i].text) for i in u])):
            out[i] = Cue(cues[i].start, cues[i].end, f"♪ {_wrap(part).strip()} ♪" if sung[i] and part.strip() else _wrap(part))
    # in start order: a split long line beside one overlapping it ended up after the next (run 183)
    res = _trim_overlaps(_reading_time(sorted(_split_long(_merge_empty(out)), key=lambda c: c.start)))
    if any(italic) or any(top):   # after merging and splitting: the style of the English cue under the cue's middle
        for n, c in enumerate(res):
            mid = (c.start + c.end) / 2
            k = next((j for j, x in enumerate(cues) if x.start <= mid < x.end), -1)
            if k < 0: continue
            t = f"<i>{c.text}</i>" if italic[k] else c.text
            res[n] = Cue(c.start, c.end, TOP + t if top[k] else t)
    return res

TOP = "{\\an8}"

def _is_top(text: str) -> bool:
    return text.lstrip().startswith(TOP)

def _strip_top(text: str) -> str:
    return text.lstrip()[len(TOP):].lstrip() if _is_top(text) else text

def _is_italic(text: str) -> bool:
    """Italics.IsWhole: the whole text in one <i>…</i>."""
    t = text.strip()
    return len(t) > 7 and t.startswith("<i>") and t.endswith("</i>") and t.find("<i>", 3) < 0

def _trim_overlaps(cues: list[Cue]) -> list[Cue]:
    """CueTranslator.TrimOverlaps: a line running up to 0.5 s into the next ends where the next begins (they flickered
    on screen together); a longer overlap, a sign during the dialogue, is kept (run 173)."""
    res = list(cues)
    for i in range(len(res) - 1):
        a, b = res[i], res[i + 1]
        if 0 < a.end - b.start <= 0.5 and b.start - a.start >= 0.5:
            res[i] = Cue(a.start, b.start, a.text)
    return res

def _split_long(cues: list[Cue]) -> list[Cue]:
    """Like CueTranslator.SplitLong: a translation too long for two lines, on screen 2 x MIN_DUR or more, becomes two
    cues one after the other, cut where both halves fit, best after punctuation and near the middle (run 80)."""
    res: list[Cue] = []
    for c in cues:
        flat = c.text.replace("\n", " "); dur = c.end - c.start; w = flat.split()
        # two speakers whose turns don't each get a line: one cue per speaker when both fit (run 216)
        turn = w.index("-", 1) if len(w) > 2 and w[0] == "-" and w.count("-") == 2 else -1
        lines = c.text.split("\n")
        if (turn > 0 and dur >= 2 * MIN_DUR and not (len(lines) == 2 and all(l.startswith("- ") for l in lines))
                and _fits(" ".join(w[:turn])) and _fits(" ".join(w[turn:]))):
            first, second = " ".join(w[:turn]), " ".join(w[turn:])
            cut = min(max(c.start + dur * len(first) / (len(first) + len(second)), c.start + MIN_DUR), c.end - MIN_DUR)
            res += [Cue(c.start, cut - GAP / 2, _wrap(first)), Cue(cut + GAP / 2, c.end, _wrap(second))]
            continue
        if _fits(flat) or dur < 2 * MIN_DUR or len(w) < 4:
            res.append(c); continue
        best, best_cost = -1, float("inf")
        for i in range(2, len(w) - 1):
            a, b = " ".join(w[:i]), " ".join(w[i:])
            if not _fits(a) or not _fits(b): continue
            cost = abs(len(a) - len(b)) / len(flat) + (0 if a[-1] in ",.;:?!…" else 0.3)
            if cost < best_cost: best, best_cost = i, cost
        if best < 0:
            res.append(c); continue
        first, second = " ".join(w[:best]), " ".join(w[best:])
        cut = min(max(c.start + dur * len(first) / (len(first) + len(second)), c.start + MIN_DUR), c.end - MIN_DUR)
        res += [Cue(c.start, cut - GAP / 2, _wrap(first)), Cue(cut + GAP / 2, c.end, _wrap(second))]
    return res

EARLY_MAX = 0.3

def _reading_time(cues: list[Cue]) -> list[Cue]:
    """Like CueTranslator.ReadingTime: a translation runs longer than the English whose timing it keeps; a cue that
    reads too fast stays up into the pause after it, never past the next cue or MAX_DUR, never shorter (run 77)."""
    res = list(cues)
    for i, c in enumerate(res):
        need = c.start + len(c.text.replace("\n", " ")) / MAX_CPS
        if need <= c.end: continue
        limit = min(res[i + 1].start - GAP if i + 1 < len(res) else need, c.start + MAX_DUR)
        res[i] = Cue(c.start, max(c.end, min(need, limit)), c.text)
    for i, c in enumerate(res):   # then an earlier start, at most EARLY_MAX, never into the previous cue (run 78)
        want = c.end - len(c.text.replace("\n", " ")) / MAX_CPS
        if want >= c.start: continue
        floor = max(c.start - EARLY_MAX, res[i - 1].end + GAP if i > 0 else 0.0)
        res[i] = Cue(min(c.start, max(floor, want)), c.end, c.text)
    return res

def _merge_empty(cues: list[Cue]) -> list[Cue]:
    """A translation can be shorter than the English (fewer words than cues). Empty cues are dropped and the previous
    cue stays up through their time instead, so no subtitle block is ever written without text."""
    res: list[Cue] = []
    for c in cues:
        if c.text.strip():
            res.append(c)
        elif res and c.start - res[-1].end < 1.0:
            res[-1] = Cue(res[-1].start, c.end, res[-1].text)
    return res
