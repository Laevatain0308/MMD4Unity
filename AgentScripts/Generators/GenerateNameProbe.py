"""Build small, independent PMX/VMD controls for black-box testing in MikuMikuDance."""

from pathlib import Path
from struct import pack

out = Path(__file__).resolve().parents[2] / "Library/MmdNameProbe"
out.mkdir(parents=True, exist_ok=True)
long_ik = "IK_123456789012A"
long_bone = "Bone12345678901A"
assert len(long_ik) == len(long_bone) == 16


def put(fmt, *values):
    data.extend(pack("<" + fmt, *values))


def text(s):
    b = s.encode("utf-16le")
    put("i", len(b))
    data.extend(b)


def pair(name):
    text(name)
    text(name)


def bone(name, x, y, parent, target=None):
    pair(name)
    put("3fbiH3f", x, y, 0, parent, int(target is not None), 0x1E if target is None else 0x3E, 0, 0.6, 0)
    if target is not None:
        put("bifibB", target, 12, 1.0, 1, target - 1, 0)


data = bytearray(b"PMX ")
put("f9B", 2.0, 8, 0, 0, 1, 1, 1, 1, 1, 1)
pair("NameProbe")
pair("Test frame 10. Left to right: short bone, long bone, morph A, morph B, short IK, long IK.")
# Six separate triangular markers. The final two are weighted to IK link bones.
put("i", 18)
for x, idx in zip(range(-5, 6, 2), [1, 2, 0, 0, 3, 6]):
    for dx, dy in [(-0.35, 0), (0, 0.7), (0.35, 0)]:
        put("8fBbf", x + dx, 8 + dy, 0, 0, 0, -1, 0, 0, 0, idx, 1)
put("i", 18)
data.extend(range(18))
put("ii", 0, 1)
pair("blue")
put("11fB5fbbBBBi", 0.1, 0.4, 0.9, 1, 0, 0, 0, 1, 0.1, 0.2, 0.4, 1, 0, 0, 0, 1, 1, -1, -1, 0, 1, 0, 0)
put("ii", 18, 9)
bone("全ての親", 0, 0, -1)
bone("ControlBone", -5, 8, 0)
bone(long_bone, -3, 8, 0)
for x, base, name in [(3, 3, "ControlIK"), (5, 6, long_ik)]:
    bone("Link" + str(base), x, 6, 0)
    bone("Tip" + str(base), x, 8, base)
    bone(name, x + 0.9, 7.8, 0, base + 1)
put("i", 2)
for m in (0, 1):
    pair("Earphone switch " + "AB"[m])
    put("BBi", 4, 1, 3)
    for i in range(6 + m * 3, 9 + m * 3):
        put("B3f", i, 0, 1.5, 0)
put("i", 3)
for name, kind, indices in [("Root", 0, [0]), ("表情", 1, [0, 1]), ("Probe", 0, range(1, 9))]:
    pair(name)
    put("Bi", int(name != "Probe"), len(indices))
    for i in indices:
        put("Bb", kind, i)
put("ii", 0, 0)
(out / "NameProbe.pmx").write_bytes(data)

for label, ik in [("Exact16", long_ik), ("Different16", long_ik[:-1] + "B"), ("Prefix15", long_ik[:-1])]:
    data = bytearray()
    put("30s20sI", b"Vocaloid Motion Data 0002", b"NameProbe", 2)
    for name in ("ControlBone", long_bone):
        put("15sI7f", name.encode("ascii"), 10, 0, 1.5, 0, 0, 0, 0, 1)
        data.extend(bytes([20] * 8 + [107] * 8) * 4)
    put("I15sIf", 1, b"Earphone switch", 10, 1)
    put("5IBI", 0, 0, 0, 1, 10, 1, 2)
    for name in ("ControlIK", ik):
        put("20sB", name.encode("ascii"), 0)
    (out / (label + ".vmd")).write_bytes(data)
print(out)
