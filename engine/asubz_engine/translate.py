"""Cue-aware translation with NLLB-200 (CTranslate2, no torch).

Cues are grouped into sentence units so mid-sentence cue splits don't hurt quality, translated as a unit, then the
translated words are redistributed over the original cues (timing is never changed).
"""
from __future__ import annotations
import sentencepiece as spm
import ctranslate2
from huggingface_hub import snapshot_download
from .cues import Cue, _wrap

REPO = "JustFrederik/nllb-200-distilled-1.3B-ct2-int8"
NLLB = {"en": "eng_Latn", "sv": "swe_Latn", "es": "spa_Latn"}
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

def _units(cues: list[Cue]) -> list[list[int]]:
    units, cur = [], []
    for i, c in enumerate(cues):
        cur.append(i)
        flat = c.text.replace("\n", " ").rstrip()
        gap = cues[i + 1].start - c.end if i + 1 < len(cues) else 99
        if flat.endswith(_END) or gap > 1.5 or len(cur) >= 4:
            units.append(cur); cur = []
    if cur: units.append(cur)
    return units

def _split(text: str, weights: list[int]) -> list[str]:
    words = text.split()
    if len(weights) == 1 or len(words) <= len(weights):
        if len(weights) == 1: return [text]
        out = words[:len(weights)-1] + [" ".join(words[len(weights)-1:])]
        return out + [""] * (len(weights) - len(out))
    total, parts, pos, acc = sum(weights), [], 0, 0
    for k, w in enumerate(weights[:-1]):
        acc += w
        end = max(pos + 1, min(round(len(words) * acc / total), len(words) - (len(weights) - 1 - k)))
        parts.append(" ".join(words[pos:end])); pos = end
    parts.append(" ".join(words[pos:]))
    return parts

def translate_cues(cues: list[Cue], src: str, tgt: str, device: str = "cuda") -> list[Cue]:
    if src == tgt: return cues
    tr, sp = _load(device)
    units = _units(cues)
    texts = [" ".join(cues[i].text.replace("\n", " ") for i in u) for u in units]
    toks = [[NLLB[src]] + sp.encode(t, out_type=str) + ["</s>"] for t in texts]
    res = tr.translate_batch(toks, target_prefix=[[NLLB[tgt]]] * len(toks), beam_size=5,
                             max_decoding_length=256, repetition_penalty=1.1, no_repeat_ngram_size=4)
    out = list(cues)
    for u, r in zip(units, res):
        hyp = sp.decode(r.hypotheses[0][1:])
        for i, part in zip(u, _split(hyp, [len(cues[i].text) for i in u])):
            out[i] = Cue(cues[i].start, cues[i].end, _wrap(part))
    return _merge_empty(out)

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
