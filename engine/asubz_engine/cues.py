"""Turn word-timed segments into well-formed subtitle cues and SRT."""
from __future__ import annotations
from dataclasses import dataclass
import re

MAX_CHARS_LINE = 42
MAX_LINES = 2
SPEAKER_SLACK = 8
MIN_DUR, MAX_DUR = 1.0, 7.0
MAX_CPS = 17.0
GAP = 0.04
LEAD = 0.20      # cue appears this long before the first word, like official subtitles (plugin: CueBuilder.Lead)
TAIL_MIN = 0.12  # and stays this long after the last word
TAIL_MAX = 0.50  # reading-speed extension never goes beyond this after the last word

@dataclass
class Cue:
    start: float
    end: float
    text: str

def _fits(text: str) -> bool:
    """True if text can be shown in <= MAX_LINES lines of <= MAX_CHARS_LINE."""
    if len(text) <= MAX_CHARS_LINE:
        return True
    w = text.split()
    return any(len(" ".join(w[:i])) <= MAX_CHARS_LINE and len(" ".join(w[i:])) <= MAX_CHARS_LINE for i in range(1, len(w)))

def _wrap(text: str) -> str:
    words = text.split()
    # two speakers ("- Where? - Here."): each turn on its own line when both fit, also when the whole would fit one
    if len(words) > 2 and words[0] == "-" and "-" in words[1:]:
        i = words.index("-", 1)
        a, b = " ".join(words[:i]), " ".join(words[i:])
        # a few characters over beats two speakers on one line (run 167; SpeakerSlack in the plugin's CueBuilder)
        if len(a) <= MAX_CHARS_LINE + SPEAKER_SLACK and len(b) <= MAX_CHARS_LINE + SPEAKER_SLACK and words.count("-") == 2:
            return f"{a}\n{b}"
    if len(text) <= MAX_CHARS_LINE:
        return text
    best, best_diff = None, 10**9
    for i in range(1, len(words)):
        a, b = " ".join(words[:i]), " ".join(words[i:])
        if len(a) <= MAX_CHARS_LINE and len(b) <= MAX_CHARS_LINE and abs(len(a) - len(b)) < best_diff:
            best, best_diff = f"{a}\n{b}", abs(len(a) - len(b))
    if best or len(words) < 2:
        return best or text
    # too long for two lines (a translation running longer than the English): the most even two lines, never one
    cut = min(range(1, len(words)), key=lambda i: max(len(" ".join(words[:i])), len(" ".join(words[i:]))))
    return " ".join(words[:cut]) + "\n" + " ".join(words[cut:])

def build_cues(words: list[tuple[float, float, str]]) -> list[Cue]:
    """words: (start, end, token) in order. Split on sentence ends, pauses, length and duration limits."""
    cues: list[Cue] = []
    cur: list[tuple[float, float, str]] = []
    cap = MAX_CHARS_LINE * MAX_LINES

    def flush():
        nonlocal cur
        if cur:
            text = " ".join(w[2].strip() for w in cur).strip()
            if text:
                cues.append(Cue(cur[0][0], cur[-1][1], text))
        cur = []

    for w in words:
        if cur:
            pause = w[0] - cur[-1][1]
            short = len(cur) < 3 and pause < 1.5   # never strand a one/two-word cue on a short pause
            if (pause > 0.8 and not short) or not _fits(" ".join(x[2].strip() for x in cur + [w])) or (w[1] - cur[0][0]) > MAX_DUR:
                flush()
        cur.append(w)
        if w[2].strip().endswith((".", "?", "!", "…")) and (cur[-1][1] - cur[0][0]) >= 1.2:
            flush()
    flush()

    # timing polish. Cues follow the speech: a short lead-in, a short tail, and extension only up to MIN_DUR or to what
    # reading speed needs *within* TAIL_MAX of the last word. Never overlap the next cue.
    for i, c in enumerate(cues):
        speech_start, speech_end = c.start, c.end
        c.start = max(speech_start - LEAD, cues[i - 1].end + GAP if i else 0.0)
        need = len(c.text.replace("\n", " ")) / MAX_CPS
        end = max(speech_end + TAIL_MIN, c.start + MIN_DUR, min(speech_end + TAIL_MAX, c.start + need))
        end = min(end, c.start + MAX_DUR)
        if i + 1 < len(cues):
            end = min(end, cues[i + 1].start - LEAD - GAP)
        c.end = max(end, speech_end if i + 1 == len(cues) else min(speech_end, end), c.start + 0.3)
        c.text = _wrap(c.text)
    return cues

def _ts(t: float) -> str:
    ms = round(t * 1000)
    h, ms = divmod(ms, 3600000); m, ms = divmod(ms, 60000); s, ms = divmod(ms, 1000)
    return f"{h:02}:{m:02}:{s:02},{ms:03}"

_SRT_TIME = re.compile(r"(\d+):(\d\d):(\d\d)[,.](\d{1,3})\s*-->\s*(\d+):(\d\d):(\d\d)[,.](\d{1,3})")

def from_srt(text: str) -> list[Cue]:
    """SRT text -> cues (the plugin's Srt.Read). Line-based: a cue's text runs to the next time line, less the cue
    number before it, so doubled line ends (\\r\\r\\n, every line then followed by a blank one) don't cut cues off."""
    def t(h, m, s, ms): return int(h) * 3600 + int(m) * 60 + int(s) + int(ms.ljust(3, "0")) / 1000
    lines = text.lstrip("\ufeff").splitlines()
    marks = [(i, m) for i, l in enumerate(lines) if (m := _SRT_TIME.search(l))]
    res = []
    for k, (i, m) in enumerate(marks):
        body = [l.strip() for l in lines[i + 1:(marks[k + 1][0] if k + 1 < len(marks) else len(lines))] if l.strip()]
        if k + 1 < len(marks) and body and body[-1].isdigit(): body.pop()   # the next cue's number
        a, b = t(*m.groups()[:4]), t(*m.groups()[4:])
        if body and b > a: res.append(Cue(a, b, "\n".join(body)))
    return sorted(res, key=lambda c: c.start)

def to_srt(cues: list[Cue]) -> str:
    """Cues without text are skipped: an empty text line would end the SRT block early."""
    keep = [c for c in cues if c.text.strip()]
    return "\n".join(f"{i}\n{_ts(c.start)} --> {_ts(c.end)}\n{c.text}\n" for i, c in enumerate(keep, 1))
