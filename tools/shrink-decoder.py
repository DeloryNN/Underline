# OPUS-MT birleşik decoder: son katmanı (lm_head) 8 bitle hesaplanacak şekilde yeniden yazar.
# Önce: önbelleksiz dalda 234 MB fp32 ağırlık, önbellekli dalda uint8 ağırlık → her yüklemede fp32'ye açılıyor.
# Sonra: iki dal da aynı uint8 ağırlığı (transpoze edilmiş) MatMulInteger ile kullanır; fp32 kopya silinir.
import sys, onnx, numpy as np
from onnx import helper, numpy_helper, TensorProto

kay, hed = sys.argv[1], sys.argv[2]
m = onnx.load(kay)
g = m.graph
inits = {t.name: t for t in g.initializer}
Wq = numpy_helper.to_array(inits["model.shared.weight_merged_0_quantized"])      # uint8 [57060, 1024]
assert Wq.dtype == np.uint8, Wq.dtype
g.initializer.append(numpy_helper.from_array(np.ascontiguousarray(Wq.T), "lm_head_W_q"))   # [1024, 57060]
# fp32 paylaşılan ağırlık artık gereksiz
g.initializer.remove(inits["model.shared.weight_merged_0"])

for br in g.node[0].attribute:
    sg = br.g
    p = "lmq_" + br.name + "_"
    yeni = []
    for n in sg.node:
        if n.name in ("Transpose_1586", "Transpose_1294", "model.shared.weight_transposed_DequantizeLinear"):
            continue
        if n.name == "/lm_head/MatMul":
            x, cikti = n.input[0], n.output[0]
            yeni += [
                helper.make_node("DynamicQuantizeLinear", [x], [p + "xq", p + "xs", p + "xzp"], name=p + "dql"),
                helper.make_node("MatMulInteger", [p + "xq", "lm_head_W_q", p + "xzp", "model.shared.weight_merged_0_zero_point"], [p + "y32"], name=p + "mmi"),
                helper.make_node("Cast", [p + "y32"], [p + "yf"], to=TensorProto.FLOAT, name=p + "cast"),
                helper.make_node("Mul", [p + "xs", "model.shared.weight_merged_0_scale"], [p + "s"], name=p + "olcek"),
                helper.make_node("Mul", [p + "yf", p + "s"], [cikti], name=p + "mul"),
            ]
            continue
        yeni.append(n)
    del sg.node[:]
    sg.node.extend(yeni)

# kullanılmayan dış ağırlık kaldı mı?
kullanilan = set()
def topla(graph):
    for n in graph.node:
        kullanilan.update(n.input)
        for a in n.attribute:
            if a.type == onnx.AttributeProto.GRAPH: topla(a.g)
topla(g)
for t in list(g.initializer):
    if t.name not in kullanilan:
        print("kullanılmıyor, silindi:", t.name)
        g.initializer.remove(t)
onnx.checker.check_model(m)
onnx.save(m, hed)
print("tamam")
