"""Cohere Transcribe 2 on the accuracy clips: writes <clip>.<tag>.json as [start, end, text, prob] like AccuracyBench.
Usage: cohere_bench.py <model id> <tag> <clip dir> [mode] [only-clip]"""
import sys, os, glob, json, time
import torch, soundfile as sf
from transformers import AutoModelForSpeechSeq2Seq, AutoProcessor
torch.set_num_threads(int(os.environ.get("THREADS", "6")))
mid, tag, d = sys.argv[1], sys.argv[2], sys.argv[3]
mode = sys.argv[4] if len(sys.argv) > 4 else "verbatim"
only = sys.argv[5] if len(sys.argv) > 5 else None
proc = AutoProcessor.from_pretrained(mid)
model = AutoModelForSpeechSeq2Seq.from_pretrained(mid, torch_dtype=torch.float32).eval()
tok = proc.tokenizer
for wav in sorted(glob.glob(os.path.join(d, "*.wav"))):
    name = os.path.basename(wav)[:-4]
    if only and only != name: continue
    audio, sr = sf.read(wav, dtype="float32")
    if audio.ndim > 1: audio = audio.mean(axis=1)
    t0 = time.time()
    inputs = proc.apply_transcription_request(audio, language="en", transcript_mode=mode, sampling_rate=sr)
    with torch.inference_mode():
        out = model.generate(**inputs, return_alignment_logits=True, output_scores=True)
    texts = proc.decode(out.sequences, skip_special_tokens=True)
    ts = proc.align_word_timestamps(texts, out.alignment_logits, inputs["attention_mask"], language="en",
                                    audio_chunk_index=inputs["audio_chunk_index"])
    words = [[w["timestamp"][0], w["timestamp"][1], w["text"], 1.0] for w in ts[0]["chunks"]]
    # per-word confidence: lowest token probability in the word, if the token split lines up with the timed words
    probs = []
    steps = torch.stack([s.float().softmax(-1) for s in out.scores], dim=1)   # chunks x steps x vocab
    gen = out.sequences[:, -steps.shape[1]:]
    for c in range(gen.shape[0]):
        cur = None
        for k, t in enumerate(gen[c].tolist()):
            if t in tok.all_special_ids: continue
            piece = tok.convert_ids_to_tokens(t); p = steps[c, k, t].item()
            if piece.startswith("\u2581") or cur is None:
                if cur is not None: probs.append(cur)
                cur = p
                if piece == "\u2581": continue
            else: cur = min(cur, p)
        if cur is not None: probs.append(cur)
    if len(probs) == len(words):
        for w, p in zip(words, probs): w[3] = p
    print(f"{name}: {len(words)} words in {time.time()-t0:.0f} s (probs {'ok' if len(probs)==len(words) else f'{len(probs)} vs {len(words)}'})", flush=True)
    json.dump(words, open(os.path.join(d, f"{name}.{tag}.json"), "w", encoding="utf-8"))
