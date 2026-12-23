"""Turns the exported encoder/decoder into weight-free graphs for the plugin: every weight that equals a tensor of
Cohere's official model.safetensors (bf16, as is or transposed / with a trailing 1-axis dropped) is moved to an
external file <name>.weights, which the plugin rebuilds from the official file; the rest (1.4 MB) stays in the graph.
Writes <out>/<name>.onnx (graph), <out>/<name>.recipe.json (offset, tensor, transform per weight, the file's size and
SHA-256). Usage: cohere_graphs.py <model.safetensors> <onnx dir> <out dir>"""
import sys, os, json, struct, hashlib
import numpy as np, onnx
from onnx import numpy_helper
st, src, out = sys.argv[1:4]; os.makedirs(out, exist_ok=True)
with open(st, "rb") as f:
    n = struct.unpack("<Q", f.read(8))[0]; hdr = json.loads(f.read(n)); base = 8 + n
    raw = {}
    for k, v in hdr.items():
        if k == "__metadata__" or v["dtype"] != "BF16": continue
        a, b = v["data_offsets"]; f.seek(base + a)
        raw[k] = (np.frombuffer(f.read(b - a), np.uint16).astype(np.uint32) << 16).view(np.float32).reshape(v["shape"])
def key(a): return (a.shape, hashlib.md5(np.ascontiguousarray(a).tobytes()).hexdigest())
index = {}
for k, a in raw.items():
    index.setdefault(key(a), (k, "none"))
    if a.ndim == 2: index.setdefault(key(a.T), (k, "transpose"))
    if a.ndim == 3 and a.shape[-1] == 1: index.setdefault(key(a[..., 0]), (k, "squeeze"))
for name in ("encoder", "decoder"):
    m = onnx.load(os.path.join(src, name + ".onnx"))
    recipe, off, h = [], 0, hashlib.sha256()
    for init in m.graph.initializer:
        a = numpy_helper.to_array(init)
        if a.dtype != np.float32 or a.size < 1024: continue
        hit = index.get(key(a))
        if not hit: continue
        data = np.ascontiguousarray(a).tobytes(); h.update(data)
        recipe.append({"tensor": hit[0], "transform": hit[1], "offset": off, "shape": list(a.shape)})
        init.ClearField("float_data"); init.ClearField("raw_data"); del init.external_data[:]
        for k, v in (("location", name + ".weights"), ("offset", str(off)), ("length", str(len(data)))):
            e = init.external_data.add(); e.key = k; e.value = v
        init.data_location = onnx.TensorProto.EXTERNAL
        off += len(data)
    onnx.save(m, os.path.join(out, name + ".onnx"))
    json.dump({"file": name + ".weights", "size": off, "sha256": h.hexdigest(), "weights": recipe},
              open(os.path.join(out, name + ".recipe.json"), "w"), indent=0)
    print(name, len(recipe), "weights,", off, "bytes external,", os.path.getsize(os.path.join(out, name + ".onnx")), "bytes graph")
