"""Reference Opus-MT (Marian) translator on plain ONNX Runtime + SentencePiece: the exact algorithm the C# plugin
port uses (Xenova ONNX export: encoder + merged decoder with KV cache). Greedy or beam search."""
import json, sys, time
from pathlib import Path
import numpy as np, onnxruntime as ort, sentencepiece as spm


class OpusMt:
    def __init__(self, d: str | Path, threads: int = 4):
        d = Path(d)
        cfg = json.loads((d / "config.json").read_text())
        self.eos, self.pad = cfg["eos_token_id"], cfg["pad_token_id"]
        self.start = cfg["decoder_start_token_id"]
        self.layers, self.heads, self.dim = cfg["decoder_layers"], cfg["decoder_attention_heads"], cfg["d_model"] // cfg["decoder_attention_heads"]
        self.vocab = json.loads((d / "vocab.json").read_text(encoding="utf-8"))
        self.inv = {i: p for p, i in self.vocab.items()}
        self.unk = self.vocab["<unk>"]
        self.src = spm.SentencePieceProcessor(model_file=str(d / "source.spm"))
        self.tgt = spm.SentencePieceProcessor(model_file=str(d / "target.spm"))
        so = ort.SessionOptions(); so.intra_op_num_threads = threads; so.inter_op_num_threads = 1
        self.enc = ort.InferenceSession(str(d / "onnx/encoder_model_int8.onnx"), so, providers=["CPUExecutionProvider"])
        self.dec = ort.InferenceSession(str(d / "onnx/decoder_model_merged_int8.onnx"), so, providers=["CPUExecutionProvider"])
        self.out_names = [o.name for o in self.dec.get_outputs()]

    def encode(self, text: str) -> list[int]:
        ids = [self.vocab.get(p, self.unk) for p in self.src.encode(text, out_type=str)]
        return ids[:510] + [self.eos]

    def decode(self, ids: list[int]) -> str:
        pieces = [self.inv[i] for i in ids if i not in (self.eos, self.pad)]
        return self.tgt.decode_pieces(pieces)

    def _step(self, tok, enc_h, mask, past):
        feed = {"input_ids": tok, "encoder_hidden_states": enc_h, "encoder_attention_mask": mask,
                "use_cache_branch": np.array([past is not None])}
        b = tok.shape[0]
        for l in range(self.layers):
            for kind in ("decoder", "encoder"):
                for kv in ("key", "value"):
                    n = f"past_key_values.{l}.{kind}.{kv}"
                    feed[n] = past[n] if past is not None else np.zeros((b, self.heads, 0, self.dim), np.float32)
        out = dict(zip(self.out_names, self.dec.run(None, feed)))
        logits = out["logits"][:, -1, :].astype(np.float32)
        new = {k.replace("present", "past_key_values"): v for k, v in out.items() if k.startswith("present")}
        if past is not None:   # the merged model returns empty encoder caches on the cached branch: keep the old ones
            for k in new:
                if ".encoder." in k: new[k] = past[k]
        return logits, new

    def translate(self, text: str, beams: int = 1, max_len: int | None = None) -> str:
        src = self.encode(text)
        ids = np.array([src], np.int64); mask = np.ones_like(ids)
        enc_h = self.enc.run(None, {"input_ids": ids, "attention_mask": mask})[0]
        max_len = max_len or min(512, int(len(src) * 2.5) + 10)
        if beams == 1:
            out, past, tok = [], None, np.array([[self.start]], np.int64)
            for _ in range(max_len):
                logits, past = self._step(tok, enc_h, mask, past)
                logits[0, self.pad] = -np.inf
                t = int(logits[0].argmax())
                if t == self.eos: break
                out.append(t); tok = np.array([[t]], np.int64)
            return self.decode(out)
        return self._beam(enc_h, mask, beams, max_len)

    def _beam(self, enc_h, mask, k, max_len):
        """Standard beam search with length penalty 1.0 (score / length), like Hugging Face's default for Marian."""
        hyps = [([], 0.0)]; past = None; done = []
        enc_k = np.repeat(enc_h, 1, 0); mask_k = mask
        tok = np.array([[self.start]], np.int64)
        for step in range(max_len):
            logits, past = self._step(tok, enc_k, mask_k, past)
            logits[:, self.pad] = -np.inf
            lp = logits - np.logaddexp.reduce(logits, axis=1, keepdims=True)
            cand = []
            for bi, (seq, sc) in enumerate(hyps):
                top = np.argpartition(-lp[bi], 2 * k)[:2 * k]
                for t in top: cand.append((sc + float(lp[bi, t]), bi, int(t)))
            cand.sort(key=lambda c: -c[0])
            nxt = []
            for sc, bi, t in cand:
                if t == self.eos:
                    done.append((hyps[bi][0], sc / (len(hyps[bi][0]) + 1)))
                else:
                    nxt.append((hyps[bi][0] + [t], sc, bi))
                if len(nxt) == k: break
            # stop when the best finished hypothesis can't be beaten (HF early_stopping=False heuristic)
            if done and len(done) >= k and max(d[1] for d in done) >= nxt[0][1] / (step + 1): break
            if not nxt: break
            sel = np.array([n[2] for n in nxt])
            past = {n: v[sel] for n, v in past.items()}
            if enc_k.shape[0] != len(sel):
                enc_k = np.repeat(enc_h, len(sel), 0); mask_k = np.repeat(mask, len(sel), 0)
            hyps = [(n[0], n[1]) for n in nxt]
            tok = np.array([[n[0][-1]] for n in nxt], np.int64)
        if not done: done = [(h[0], h[1] / max(1, len(h[0]))) for h in hyps]
        return self.decode(max(done, key=lambda d: d[1])[0])


if __name__ == "__main__":
    import sacrebleu, glob, os
    n = int(sys.argv[1]) if len(sys.argv) > 1 else 200
    en = open("bench/flores/x/flores101_dataset/devtest/eng.devtest", encoding="utf-8").read().splitlines()[:n]
    res = {}
    for lang, code in (("sv", "swe"), ("es", "spa")):
        ref = open(f"bench/flores/x/flores101_dataset/devtest/{code}.devtest", encoding="utf-8").read().splitlines()[:n]
        d = glob.glob(os.path.expanduser(f"~/.cache/huggingface/hub/models--Xenova--opus-mt-en-{lang}/snapshots/*"))[0]
        m = OpusMt(d, threads=8)
        for beams in (1, 4):
            t = time.time(); hyp = [m.translate(x, beams) for x in en]; dt = time.time() - t
            chrf = sacrebleu.corpus_chrf(hyp, [ref], word_order=2).score; bleu = sacrebleu.corpus_bleu(hyp, [ref]).score
            res[f"en->{lang} beam{beams}"] = dict(chrf2=round(chrf, 1), bleu=round(bleu, 1), sec_per_sentence=round(dt / n, 3))
            print(lang, beams, res[f"en->{lang} beam{beams}"], "|", hyp[0], flush=True)
    Path("bench/opus_results.json").write_text(json.dumps(res, indent=1))
