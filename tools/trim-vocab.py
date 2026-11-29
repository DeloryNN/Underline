# OPUS-MT en→tr: ortak sözlüğü (57.060 parça) iki tarafa göre küçültür.
#  - encoder: kelime tablosunda (embed_tokens) yalnızca source.spm'deki parçalar kalır
#  - decoder: kelime tablosu (shared Gather), son katman (lm_head_W_q) ve final_logits_bias yalnızca target.spm'deki parçalar
#  (+ eos, pad, unk her iki tarafta). Kalan gerçek kimlikler sırayla encoder_ids.json / decoder_ids.json'a yazılır;
#  uygulama (Opus.cs) girdileri bu listelere göre sıkıştırır, decoder çıktısını gerçek kimliğe geri çevirir.
# Önce tools/shrink-decoder.py uygulanmış olmalı (lm_head_W_q gerekiyor).
# Kullanım: python trim-vocab.py <model klasörü> <çıktı klasörü>
import sys, os, json, onnx, numpy as np
from onnx import numpy_helper

kay, hed = sys.argv[1], sys.argv[2]
os.makedirs(hed, exist_ok=True)

def varint(b, i):
    v = k = 0
    while True:
        x = b[i]; i += 1; v |= (x & 0x7F) << k
        if not x & 0x80: return v, i
        k += 7

def atla(b, i, t):
    if t == 0: return varint(b, i)[1]
    if t == 1: return i + 8
    if t == 2: u, i = varint(b, i); return i + u
    if t == 5: return i + 4
    raise ValueError(t)

def spm_parcalari(yol):
    b = open(yol, "rb").read(); i = 0; l = []
    while i < len(b):
        a, i = varint(b, i)
        if a >> 3 == 1 and a & 7 == 2:
            u, i = varint(b, i); son = i + u; p = None
            while i < son:
                a2, i = varint(b, i)
                if a2 >> 3 == 1 and a2 & 7 == 2: u2, i = varint(b, i); p = b[i:i + u2].decode("utf-8"); i += u2
                else: i = atla(b, i, a2 & 7)
            i = son
            if p is not None: l.append(p)
        else: i = atla(b, i, a & 7)
    return l

voc = json.load(open(os.path.join(kay, "vocab.json"), encoding="utf-8"))
cfg = json.load(open(os.path.join(kay, "config.json"), encoding="utf-8"))
V = cfg["vocab_size"]
ozel = {cfg["eos_token_id"], cfg["pad_token_id"], cfg["decoder_start_token_id"], voc["<unk>"]}

def liste(spm):
    s = set(ozel)
    for p in spm_parcalari(os.path.join(kay, spm)):
        if p in voc: s.add(voc[p])
    return sorted(s)

enc_ids, dec_ids = liste("source.spm"), liste("target.spm")
print("encoder:", len(enc_ids), "decoder:", len(dec_ids), "/", V)

def kes(g, ad, idler, eksen):
    t = next(t for t in g.initializer if t.name == ad)
    a = numpy_helper.to_array(t)
    assert a.shape[eksen] == V, (ad, a.shape)
    yeni = numpy_helper.from_array(np.ascontiguousarray(np.take(a, idler, axis=eksen)), ad)
    t.CopyFrom(yeni)

def cikti_boyu(g, ad, n):
    for o in g.output:
        if o.name == ad: o.type.tensor_type.shape.dim[2].dim_value = n

m = onnx.load(os.path.join(kay, "encoder.onnx"))
kes(m.graph, "embed_tokens.weight_quantized", enc_ids, 0)
onnx.checker.check_model(m); onnx.save(m, os.path.join(hed, "encoder.onnx"))

m = onnx.load(os.path.join(kay, "decoder.onnx"))
g = m.graph
kes(g, "model.shared.weight_merged_0_quantized", dec_ids, 0)
kes(g, "lm_head_W_q", dec_ids, 1)
kes(g, "final_logits_bias_merged_0", dec_ids, 1)
cikti_boyu(g, "logits", len(dec_ids))
for br in g.node[0].attribute: cikti_boyu(br.g, "logits", len(dec_ids))
onnx.checker.check_model(m); onnx.save(m, os.path.join(hed, "decoder.onnx"))

json.dump(enc_ids, open(os.path.join(hed, "encoder_ids.json"), "w"))
json.dump(dec_ids, open(os.path.join(hed, "decoder_ids.json"), "w"))
print("tamam")
