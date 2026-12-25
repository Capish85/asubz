"""Exports Cohere Transcribe 2 (Nano) to ONNX for the plugin's built-in engine: an encoder (log-mel features -> the
decoder's cross-attention keys/values per layer and the two word-timing heads' logits) and a decoder step with an
explicit self-attention cache. The decoder step re-implements the transformers decoder (RMSNorm, QK-norm, RoPE, GQA)
on the model's own weights, so the graph needs no cache classes. Usage: cohere_export.py <model dir> <out dir> [wav]"""
import sys, os, json
import numpy as np, torch, torch.nn as nn, soundfile as sf
from transformers import AutoModelForSpeechSeq2Seq, AutoProcessor

def rms(x, w, eps):
    x32 = x.float(); return w * (x32 * torch.rsqrt(x32.pow(2).mean(-1, keepdim=True) + eps))

def rot_half(x):
    h = x.shape[-1] // 2; return torch.cat((-x[..., h:], x[..., :h]), dim=-1)

class Encoder(nn.Module):
    def __init__(self, m):
        super().__init__(); self.m = m
        hc = m.config.alignment_head_config; self.layers = [hc.word_timestamp_layer + 1, hc.word_boundary_layer + 1]
    def forward(self, features, mask):                 # features 1 x T x 128, mask 1 x T (1 = real frame)
        enc = self.m.model.encoder(features, attention_mask=mask, output_hidden_states=self.layers)
        al = self.m.get_alignment_logits(enc, features, mask)
        proj = self.m.model.multi_modal_projector(enc.last_hidden_state)      # 1 x F x 1024
        ks, vs = [], []
        for layer in self.m.model.decoder.layers:
            a = layer.encoder_attn; b, f, _ = proj.shape
            ks.append(a.k_norm(a.k_proj(proj).view(b, f, -1, a.head_dim)).transpose(1, 2))
            vs.append(a.v_proj(proj).view(b, f, -1, a.head_dim).transpose(1, 2))
        em = self.m.model.encoder._get_output_attention_mask(mask, proj.shape[1])     # 1 x F
        bias = torch.where(em.bool(), 0.0, float("-inf")).to(torch.float32)[:, None, None, :]
        return torch.stack(ks), torch.stack(vs), al.word_timestamp_logits, al.word_boundary_logits, bias

class DecoderStep(nn.Module):
    def __init__(self, m):
        super().__init__(); self.m = m; d = m.model.decoder; self.d = d
        c = d.config; self.hd = c.head_dim; self.nh = c.num_attention_heads; self.nkv = c.num_key_value_heads
        self.eps = c.rms_norm_eps; self.register_buffer("inv_freq", d.rotary_emb.inv_freq.clone(), persistent=False)
    def forward(self, ids, past_k, past_v, cross_k, cross_v, cross_bias):
        # ids: b x n; past: L x b x nkv x P x hd; cross: L x b x nh x F x hd; cross_bias: b x 1 x 1 x F (run 143: a
        # batch of chunks decoded together reads the weights once per step for all of them)
        b = ids.shape[0]; n = ids.shape[1]; p = past_k.shape[3]
        pos = torch.arange(n, dtype=torch.float32) + p
        fr = pos[:, None] * self.inv_freq[None, :]; emb = torch.cat((fr, fr), -1)
        cos, sin = emb.cos()[None, None], emb.sin()[None, None]
        x = self.d.embed_tokens(ids)
        causal = torch.triu(torch.full((n, n + p), float("-inf")), diagonal=p + 1)
        nk, nv = [], []
        for i, layer in enumerate(self.d.layers):
            sa = layer.self_attn; h = rms(x, layer.input_layernorm.weight, self.eps)
            q = rms(sa.q_proj(h).view(b, n, self.nh, self.hd), sa.q_norm.weight, self.eps).transpose(1, 2)
            k = rms(sa.k_proj(h).view(b, n, self.nkv, self.hd), sa.k_norm.weight, self.eps).transpose(1, 2)
            v = sa.v_proj(h).view(b, n, self.nkv, self.hd).transpose(1, 2)
            q = q * cos + rot_half(q) * sin; k = k * cos + rot_half(k) * sin
            k = torch.cat((past_k[i], k), 2); v = torch.cat((past_v[i], v), 2); nk.append(k); nv.append(v)
            g = self.nh // self.nkv
            kk = k.repeat_interleave(g, 1); vv = v.repeat_interleave(g, 1)
            w = torch.softmax(q @ kk.transpose(2, 3) * self.hd ** -0.5 + causal, -1)
            x = x + sa.o_proj((w @ vv).transpose(1, 2).reshape(b, n, -1))
            ca = layer.encoder_attn; h = rms(x, layer.post_attention_layernorm.weight, self.eps)
            q = rms(ca.q_proj(h).view(b, n, self.nh, self.hd), ca.q_norm.weight, self.eps).transpose(1, 2)
            w = torch.softmax(q @ cross_k[i].transpose(2, 3) * self.hd ** -0.5 + cross_bias, -1)
            x = x + ca.o_proj((w @ cross_v[i]).transpose(1, 2).reshape(b, n, -1))
            x = x + layer.mlp(rms(x, layer.final_layernorm.weight, self.eps))
        logits = self.m.proj_out(rms(x[:, -1:], self.d.norm.weight, self.eps))
        return logits[:, -1], torch.stack(nk), torch.stack(nv)

def greedy(step, prompt, ck, cv, cb, eos, L, nkv, hd, maxlen=440):
    pk = torch.zeros(L, 1, nkv, 0, hd); pv = torch.zeros(L, 1, nkv, 0, hd); ids = prompt; out = []
    for _ in range(maxlen):
        logits, pk, pv = step(ids, pk, pv, ck, cv, cb)
        t = int(logits.argmax(-1)); 
        if t == eos: break
        out.append(t); ids = torch.tensor([[t]])
    return out

if __name__ == "__main__":
    mdir, out = sys.argv[1], sys.argv[2]; os.makedirs(out, exist_ok=True)
    wav = sys.argv[3] if len(sys.argv) > 3 else None
    torch.set_num_threads(6)
    proc = AutoProcessor.from_pretrained(mdir)
    m = AutoModelForSpeechSeq2Seq.from_pretrained(mdir, dtype=torch.float32).eval()
    audio, sr = sf.read(wav, dtype="float32"); off = int(os.environ.get("OFFSET", "0")); audio = audio[sr * off: sr * (off + 30)]
    inp = proc.apply_transcription_request(audio, language="en", transcript_mode="verbatim", sampling_rate=sr)
    feats = inp["input_features"]; prompt = inp["decoder_input_ids"]
    print("features", tuple(feats.shape), "prompt", prompt.tolist(), proc.tokenizer.convert_ids_to_tokens(prompt[0]))
    with torch.inference_mode():
        ref = m.generate(**inp)[0].tolist()
        enc, step = Encoder(m).eval(), DecoderStep(m).eval()
        ck, cv, ts, wb, cb = enc(feats, inp["attention_mask"])
        r = m.generate(**inp, return_alignment_logits=True).alignment_logits
        print("timing logits diff", (ts - r.word_timestamp_logits).abs().max().item(), (wb - r.word_boundary_logits).abs().max().item())
        c = m.config.decoder_config
        mine = greedy(step, prompt, ck, cv, cb, c.eos_token_id, c.num_hidden_layers, c.num_key_value_heads, c.head_dim)
    ref_gen = [t for t in ref[prompt.shape[1]:] if t != c.eos_token_id and t != c.pad_token_id]
    print("same tokens as generate:", ref_gen == mine, len(ref_gen), len(mine))
    print(proc.tokenizer.decode(mine))
    json.dump({"prompt_verbatim_en": prompt[0].tolist(), "eos": c.eos_token_id, "layers": c.num_hidden_layers,
               "kv_heads": c.num_key_value_heads, "heads": c.num_attention_heads, "head_dim": c.head_dim,
               "features_shape": list(feats.shape), "ts_shape": list(ts.shape), "wb_shape": list(wb.shape)},
              open(os.path.join(out, "export_info.json"), "w"), indent=1)
    if os.environ.get("EXPORT") != "1": sys.exit(0)
    with torch.inference_mode():
        torch.onnx.export(enc, (feats, inp["attention_mask"]), os.path.join(out, "encoder.onnx"), dynamo=False, opset_version=17,
                          input_names=["features", "mask"], output_names=["cross_k", "cross_v", "timestamp_logits", "boundary_logits", "cross_bias"],
                          dynamic_axes={"features": {1: "frames"}, "mask": {1: "frames"}, "cross_k": {3: "enc"}, "cross_v": {3: "enc"},
                                        "timestamp_logits": {1: "enc"}, "boundary_logits": {1: "enc"}, "cross_bias": {3: "enc"}})
        pk = torch.zeros(c.num_hidden_layers, 1, c.num_key_value_heads, 3, c.head_dim)
        pk = pk.expand(-1, 2, -1, -1, -1).contiguous()   # traced with a batch of 2 so the batch axis stays symbolic
        ck2, cv2, cb2 = ck.expand(-1, 2, -1, -1, -1).contiguous(), cv.expand(-1, 2, -1, -1, -1).contiguous(), cb.expand(2, -1, -1, -1).contiguous()
        torch.onnx.export(step, (torch.tensor([[5, 6], [5, 6]]), pk, pk.clone(), ck2, cv2, cb2), os.path.join(out, "decoder.onnx"), dynamo=False, opset_version=17,
                          input_names=["ids", "past_k", "past_v", "cross_k", "cross_v", "cross_bias"], output_names=["logits", "present_k", "present_v"],
                          dynamic_axes={"ids": {0: "batch", 1: "n"}, "past_k": {1: "batch", 3: "past"}, "past_v": {1: "batch", 3: "past"},
                                        "cross_k": {1: "batch", 3: "enc"}, "cross_v": {1: "batch", 3: "enc"}, "cross_bias": {0: "batch", 3: "enc"},
                                        "logits": {0: "batch"}, "present_k": {1: "batch", 3: "total"}, "present_v": {1: "batch", 3: "total"}})
    print("exported")
