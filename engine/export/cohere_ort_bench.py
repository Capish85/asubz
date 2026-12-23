"""Transcribes the accuracy clips with the exported ONNX models (the processor's own 35 s chunking), for checking an
export or a quantization against the PyTorch scores. Writes <clip>.<tag>.json (words, no times).
Usage: cohere_ort_bench.py <model dir> <onnx dir> <clip dir> <tag> <encoder file> <decoder file>"""
import sys, os, glob, json, time
import numpy as np, onnxruntime as ort, soundfile as sf
from transformers import AutoProcessor
mdir, odir, d, tag, encf, decf = sys.argv[1:7]
info = json.load(open(os.path.join(odir, "export_info.json")))
so = ort.SessionOptions(); so.intra_op_num_threads = int(os.environ.get("THREADS", "6"))
enc = ort.InferenceSession(os.path.join(odir, encf), so); dec = ort.InferenceSession(os.path.join(odir, decf), so)
proc = AutoProcessor.from_pretrained(mdir); tok = proc.tokenizer
L, H, D = info["layers"], info["kv_heads"], info["head_dim"]
total = 0
for wav in sorted(glob.glob(os.path.join(d, "*.wav"))):
    name = os.path.basename(wav)[:-4]; audio, sr = sf.read(wav, dtype="float32")
    inp = proc.apply_transcription_request(audio, language="en", transcript_mode="verbatim", sampling_rate=sr)
    feats = inp["input_features"].numpy(); mask = inp["attention_mask"].numpy().astype(bool); prompt = inp["decoder_input_ids"][0].tolist()
    t0 = time.time(); texts = []
    for c in range(feats.shape[0]):
        ck, cv, ts, wb, cb = enc.run(None, {"features": feats[c:c+1], "mask": mask[c:c+1]})
        pk = np.zeros((L, 1, H, 0, D), np.float32); pv = pk.copy(); ids = np.array([prompt], np.int64); out = []
        for _ in range(440):
            lg, pk, pv = dec.run(None, {"ids": ids, "past_k": pk, "past_v": pv, "cross_k": ck, "cross_v": cv, "cross_bias": cb})
            t = int(lg.argmax(-1)[0])
            if t == info["eos"]: break
            out.append(t); ids = np.array([[t]], np.int64)
        texts.append(tok.decode(out, skip_special_tokens=True))
    dt = time.time() - t0; total += dt
    words = [[0, 0, w, 1.0] for w in " ".join(texts).split()]
    json.dump(words, open(os.path.join(d, f"{name}.{tag}.json"), "w", encoding="utf-8"))
    print(f"{name}: {len(words)} words, {feats.shape[0]} chunks, {dt:.0f} s", flush=True)
print(f"total {total:.0f} s")
