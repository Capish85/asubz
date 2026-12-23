"""Runs the exported ONNX encoder/decoder greedily and compares with transformers' generate on stretches of a wav.
Usage: cohere_verify.py <model dir> <onnx dir> <wav> [encoder file] [decoder file]"""
import sys, os, json, time
import numpy as np, onnxruntime as ort, soundfile as sf, torch
from transformers import AutoModelForSpeechSeq2Seq, AutoProcessor
mdir, odir, wav = sys.argv[1:4]
encf = sys.argv[4] if len(sys.argv) > 4 else "encoder.onnx"; decf = sys.argv[5] if len(sys.argv) > 5 else "decoder.onnx"
info = json.load(open(os.path.join(odir, "export_info.json")))
so = ort.SessionOptions(); so.intra_op_num_threads = 6
enc = ort.InferenceSession(os.path.join(odir, encf), so); dec = ort.InferenceSession(os.path.join(odir, decf), so)
proc = AutoProcessor.from_pretrained(mdir); m = AutoModelForSpeechSeq2Seq.from_pretrained(mdir, dtype=torch.float32).eval()
audio, sr = sf.read(wav, dtype="float32"); torch.set_num_threads(6)
def run(feats, mask, prompt):
    ck, cv, ts, wb, cb = enc.run(None, {"features": feats, "mask": mask})
    L, H, D = info["layers"], info["kv_heads"], info["head_dim"]
    pk = np.zeros((L, 1, H, 0, D), np.float32); pv = pk.copy(); ids = np.array([prompt], np.int64); out = []
    for _ in range(440):
        lg, pk, pv = dec.run(None, {"ids": ids, "past_k": pk, "past_v": pv, "cross_k": ck, "cross_v": cv, "cross_bias": cb})
        t = int(lg.argmax(-1)[0])
        if t == info["eos"]: break
        out.append(t); ids = np.array([[t]], np.int64)
    return out, ts, wb
same = 0; total = 0
for off, ln in [(60, 30), (300, 12), (420, 35), (500, 5), (610, 21)]:
    a = audio[sr * off: sr * (off + ln)]
    inp = proc.apply_transcription_request(a, language="en", transcript_mode="verbatim", sampling_rate=sr)
    with torch.inference_mode(): ref = m.generate(**inp, return_alignment_logits=True)
    refg = [t for t in ref.sequences[0].tolist()[inp["decoder_input_ids"].shape[1]:] if t not in (info["eos"], 2)]
    t0 = time.time(); mine, ts, wb = run(inp["input_features"].numpy(), inp["attention_mask"].numpy().astype(bool), inp["decoder_input_ids"][0].tolist()); dt = time.time() - t0
    dts = np.abs(ts - ref.alignment_logits.word_timestamp_logits.numpy()).max(); dwb = np.abs(wb - ref.alignment_logits.word_boundary_logits.numpy()).max()
    total += 1; same += refg == mine
    print(f"{off}+{ln}s: same={refg == mine} ({len(mine)} tok, {dt:.1f}s) ts diff {dts:.2e} wb diff {dwb:.2e} | {proc.tokenizer.decode(mine)[:70]}", flush=True)
print(f"{same}/{total} identical")
