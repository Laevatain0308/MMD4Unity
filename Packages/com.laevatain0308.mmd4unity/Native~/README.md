# Building the bundled physics libraries

MMD4Unity ships **modified** Bullet 2.75 builds. Users install the prebuilt libraries under
`Runtime/Plugins`. This directory is for maintainers and is excluded from Unity asset import.

The CMake target fetches [Bullet 2.75](https://storage.googleapis.com/google-code-archive-downloads/v2/code.google.com/bullet/bullet-2.75.zip)
and checks the SHA-256 pinned in [CMakeLists.txt](CMakeLists.txt). For offline builds pass
`-DFETCHCONTENT_SOURCE_DIR_BULLET=/path/to/bullet-2.75` pointing to the extracted directory
containing `src/`. See [Bullet's license](../Runtime/Plugins/Bullet-LICENSE.txt).

## Changes from upstream

The patch steps in CMakeLists.txt operate on a build-tree copy. They fix Win64 pointer
arithmetic, isolate or remove shared counters, avoid shared fixed-body writes, disable
profiling, initialize contact part IDs and expose raw contact restoration. BulletWorld.h
configures the solver. BulletCheckpoint.h stores body, broadphase and contact state.
MmdBullet.cpp exposes the C ABI. The optional historical Jolt comparison is off by default
and Jolt is not linked into MmdBullet.

## Rebuild

Use CMake 3.24 or newer and a C++17 compiler. Run from the package root.

macOS (Apple Clang):

```sh
cmake -S Native~ -B Native~/build-mac -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_OSX_DEPLOYMENT_TARGET=11.0 '-DCMAKE_OSX_ARCHITECTURES=arm64;x86_64'
cmake --build Native~/build-mac --config Release --parallel
ditto Native~/build-mac/MmdBullet.bundle Runtime/Plugins/MmdBullet.bundle
codesign --force --sign - --timestamp=none Runtime/Plugins/MmdBullet.bundle
codesign --verify --strict Runtime/Plugins/MmdBullet.bundle
python3 Native~/verify.py
```

Windows (Visual Studio x64, PowerShell):

```powershell
cmake -S Native~ -B Native~/build-win -A x64
cmake --build Native~/build-win --config Release --parallel
Copy-Item Native~/build-win/Release/MmdBullet.dll Runtime/Plugins/x86_64/MmdBullet.dll
python Native~/verify.py
```

Preserve both PluginImporter meta files. Run the smoke test on each target OS and the
package EditMode tests before releasing. Restart Unity after replacing a loaded library.
When changing the C ABI, update the managed and native versions and rebuild both binaries.
