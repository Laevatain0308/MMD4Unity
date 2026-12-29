"""Smoke-test the actual distributed library on its target OS with Python 3."""
import ctypes as c
from pathlib import Path
import re
import sys

root = Path(__file__).resolve().parents[1] / "Runtime"
platforms = {"darwin": "MmdBullet.bundle/Contents/MacOS/MmdBullet",
             "win32": "x86_64/MmdBullet.dll"}
if sys.platform not in platforms:
    sys.exit("Run on macOS or Windows x64")
lib = c.CDLL(str(root / "Plugins" / platforms[sys.platform]))
bridge = (root / "Animation/Physics/MmdBullet.cs").read_text(encoding="utf-8")
for symbol in re.findall(r"extern \w+ (mmd_\w+)\(", bridge):
    getattr(lib, symbol)
abi = int(re.search(r"AbiVersion = (\d+)", bridge)[1])
if lib.mmd_abi() != abi:
    sys.exit("Native and managed ABI versions differ")

Pose = c.c_float * 7


class Rigid(c.Structure):
    _fields_ = [("rest", Pose), ("flags", c.c_int * 4), ("values", c.c_float * 8)]


def check(ok, message):
    if not ok:
        raise RuntimeError(message)


lib.mmd_create.restype = c.c_void_p
bodies = (Rigid * 2)(
    Rigid(Pose(0, -1, 0, 0, 0, 0, 1), (0, 1, 0, 65535), (5, 1, 5, 0, 0, 0, 0, .5)),
    Rigid(Pose(0, 1, 0, 0, 0, 0, 1), (1, 1, 0, 65535), (.5, .5, .5, 1, 0, 0, 0, .5)))
targets = (Pose * 2)(*(b.rest for b in bodies))
left, right = (Pose * 2)(), (Pose * 2)()
worlds = []
try:
    for _ in range(2):
        world = c.c_void_p(lib.mmd_create(2, bodies, 0, None, targets))
        check(world, "World creation failed")
        worlds.append(world)
    a, b = worlds
    for _ in range(120):
        check(lib.mmd_step(a, 2, targets, left), "Step failed")
    size = lib.mmd_checkpoint_capture(a)
    check(size > 0, "No checkpoint")
    data = c.create_string_buffer(size)
    check(lib.mmd_checkpoint_read(a, data, size) == size, "Short checkpoint")
    # The last contact is a 132-byte ContactRecord. Primitive shapes have no part or triangle IDs.
    count = c.c_int32.from_buffer(data, 108).value
    check(count > 0, "Fixture lost contact")
    for i in range(count):
        ids = (c.c_int32 * 4).from_buffer(data, size - (i + 1) * 132 + 72)
        check(list(ids) == [-1] * 4, "Uninitialized primitive contact IDs")
    check(lib.mmd_checkpoint_load(b, data, size, right), "Load failed")
    check(bytes(left) == bytes(right), "Restored pose differs")
    for frame in range(300):
        for w, result in zip(worlds, (left, right)):
            check(lib.mmd_step(w, 2, targets, result), "Continuation failed")
        check(bytes(left) == bytes(right), f"Diverged at frame {frame}")
finally:
    for world in worlds:
        lib.mmd_destroy(world)
print(f"ABI {abi}, exports, contact IDs and 300 continuation steps passed")
