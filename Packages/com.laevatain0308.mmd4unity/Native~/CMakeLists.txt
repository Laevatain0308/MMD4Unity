cmake_minimum_required(VERSION 3.24)
project(MmdPhysics LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
include(FetchContent)
option(MMD_BUILD_TRIAL "Build the historical comparison fixture" OFF)
if(MMD_BUILD_TRIAL)
FetchContent_Declare(jolt URL https://codeload.github.com/jrouwe/JoltPhysics/tar.gz/refs/tags/v5.3.0
    URL_HASH SHA256=e7f9621e480646c434150e1fbe3a9410f4ec4b04ffe54791e0678326b741b918 SOURCE_SUBDIR Build)
endif()
FetchContent_Declare(bullet URL https://storage.googleapis.com/google-code-archive-downloads/v2/code.google.com/bullet/bullet-2.75.zip
    URL_HASH SHA256=fe2e369593b034c00a1245676edd8417a58c8030a94e061220f0c228ca61fe8f SOURCE_SUBDIR no_cmake)
if(MMD_BUILD_TRIAL)
foreach(opt OVERRIDE_CXX_FLAGS INTERPROCEDURAL_OPTIMIZATION ENABLE_ALL_WARNINGS GENERATE_DEBUG_SYMBOLS ENABLE_INSTALL
        PROFILER_IN_DEBUG_AND_RELEASE DEBUG_RENDERER_IN_DEBUG_AND_RELEASE USE_AVX USE_AVX2 USE_SSE4_1 USE_SSE4_2 USE_LZCNT USE_TZCNT USE_F16C USE_FMADD USE_STATIC_MSVC_RUNTIME_LIBRARY)
    set(${opt} OFF CACHE BOOL "" FORCE)
endforeach()
set(CROSS_PLATFORM_DETERMINISTIC ON CACHE BOOL "" FORCE)
FetchContent_MakeAvailable(jolt)
endif()
FetchContent_MakeAvailable(bullet)

# Patch Bullet 2.75 into a build-tree copy for multi-world thread safety,
# Win64 LLP64 pointer sizing, and exact persistent-manifold checkpoint restore.
set(bullet_patched "${CMAKE_CURRENT_BINARY_DIR}/bullet-2.75-patched/src")
file(SHA256 "${CMAKE_CURRENT_LIST_FILE}" patch_version)
if(EXISTS "${bullet_patched}/.patched")
    file(READ "${bullet_patched}/.patched" applied_version)
endif()
if(NOT applied_version STREQUAL patch_version)
    # Always patch pristine files when the patch set changes.
    file(GLOB_RECURSE bullet_files RELATIVE "${bullet_SOURCE_DIR}/src" "${bullet_SOURCE_DIR}/src/*")
    foreach(src IN LISTS bullet_files)
        configure_file("${bullet_SOURCE_DIR}/src/${src}" "${bullet_patched}/${src}" COPYONLY)
    endforeach()
    # 1. btAlignedAllocator.cpp: thread_local leak counters (+ LLP64 fix on Win64)
    file(READ "${bullet_patched}/LinearMath/btAlignedAllocator.cpp" _s)
    string(REPLACE "int gNumAlignedAllocs = 0;" "thread_local int gNumAlignedAllocs = 0;" _s "${_s}")
    string(REPLACE "int gNumAlignedFree = 0;" "thread_local int gNumAlignedFree = 0;" _s "${_s}")
    string(REPLACE "int gTotalBytesAlignedAllocs = 0;" "thread_local int gTotalBytesAlignedAllocs = 0;" _s "${_s}")
    if(WIN32)
        string(REPLACE "unsigned long" "size_t" _s "${_s}")
    endif()
    file(WRITE "${bullet_patched}/LinearMath/btAlignedAllocator.cpp" "${_s}")
    # 2. btRigidBody.cpp: atomic uniqueId
    file(READ "${bullet_patched}/BulletDynamics/Dynamics/btRigidBody.cpp" _s)
    string(REPLACE "#include \"btRigidBody.h\"" "#include \"btRigidBody.h\"\n#include <atomic>" _s "${_s}")
    string(REPLACE "static int uniqueId = 0;" "static std::atomic<int> uniqueId{0};" _s "${_s}")
    file(WRITE "${bullet_patched}/BulletDynamics/Dynamics/btRigidBody.cpp" "${_s}")
    # 3. btTypedConstraint.cpp: avoid mutating shared static s_fixed in constructors
    file(READ "${bullet_patched}/BulletDynamics/ConstraintSolver/btTypedConstraint.cpp" _s)
    string(REPLACE "s_fixed.setMassProps(btScalar(0.),btVector3(btScalar(0.),btScalar(0.),btScalar(0.)));" "(void)0;" _s "${_s}")
    file(WRITE "${bullet_patched}/BulletDynamics/ConstraintSolver/btTypedConstraint.cpp" "${_s}")
    # 4. btCollisionWorld.cpp: thread_local reportMe
    file(READ "${bullet_patched}/BulletCollision/CollisionDispatch/btCollisionWorld.cpp" _s)
    string(REPLACE "static bool reportMe = true;" "thread_local bool reportMe = true;" _s "${_s}")
    file(WRITE "${bullet_patched}/BulletCollision/CollisionDispatch/btCollisionWorld.cpp" "${_s}")
    # 5. Strip write-only global debug stat counters across broadphase/narrowphase/solver
    foreach(_rel
        BulletCollision/BroadphaseCollision/btOverlappingPairCache.h
        BulletCollision/BroadphaseCollision/btOverlappingPairCache.cpp
        BulletCollision/BroadphaseCollision/btAxisSweep3.h
        BulletCollision/BroadphaseCollision/btSimpleBroadphase.cpp
        BulletCollision/BroadphaseCollision/btMultiSapBroadphase.cpp
        BulletCollision/CollisionDispatch/btCollisionDispatcher.cpp
        BulletCollision/NarrowPhaseCollision/btGjkPairDetector.cpp
        BulletDynamics/ConstraintSolver/btSequentialImpulseConstraintSolver.cpp
        BulletDynamics/Dynamics/btDiscreteDynamicsWorld.cpp)
        file(READ "${bullet_patched}/${_rel}" _s)
        string(REGEX REPLACE "(gAddedPairs|gOverlappingPairs|gFindPairs|gRemovePairs|gNumManifold|gNumDeepPenetrationChecks|gNumGjkChecks|gNumSplitImpulseRecoveries|gNumClampedCcdMotions)[ \t]*(\\+\\+|--|\\+=[^;]+|-=[^;]+)[ \t]*;" "(void)0;" _s "${_s}")
        file(WRITE "${bullet_patched}/${_rel}" "${_s}")
    endforeach()
    # 6. btPersistentManifold.h: raw contact restore helper for bit-exact checkpoints
    file(READ "${bullet_patched}/BulletCollision/NarrowPhaseCollision/btPersistentManifold.h" _s)
    string(REPLACE
        "SIMD_FORCE_INLINE int\tgetNumContacts() const { return m_cachedPoints;}"
        "SIMD_FORCE_INLINE int\tgetNumContacts() const { return m_cachedPoints;}\n\tvoid setRawPoints(int n, const btManifoldPoint *pts) { m_cachedPoints = n; for (int i = 0; i < n; i++) { m_pointCache[i] = pts[i]; m_pointCache[i].m_userPersistentData = 0; } }"
        _s "${_s}")
    file(WRITE "${bullet_patched}/BulletCollision/NarrowPhaseCollision/btPersistentManifold.h" "${_s}")
    file(WRITE "${bullet_patched}/.patched" "${patch_version}")
endif()

file(GLOB_RECURSE sources "${bullet_patched}/BulletDynamics/*.cpp"
    "${bullet_patched}/BulletCollision/*.cpp" "${bullet_patched}/LinearMath/*.cpp")
list(FILTER sources EXCLUDE REGEX "Bullet-C-API.cpp")

add_library(Bullet275 STATIC ${sources})
target_compile_definitions(Bullet275 PUBLIC BT_NO_PROFILE=1 DEBUG_PART_INDEX=1)
target_include_directories(Bullet275 PRIVATE "${bullet_patched}/LinearMath")
target_include_directories(Bullet275 PUBLIC "${bullet_patched}")
if(NOT MSVC)
    target_compile_options(Bullet275 PRIVATE -w -ffp-contract=off)
endif()
add_library(MmdBullet MODULE MmdBullet.cpp)
target_link_libraries(MmdBullet PRIVATE Bullet275)
set_target_properties(MmdBullet PROPERTIES PREFIX "")
if(APPLE)
    set_target_properties(MmdBullet PROPERTIES BUNDLE TRUE BUNDLE_EXTENSION bundle MACOSX_BUNDLE_INFO_PLIST "${CMAKE_CURRENT_SOURCE_DIR}/Bundle.plist")
endif()
if(MMD_BUILD_TRIAL)
add_library(MmdTrial SHARED Bridge.cpp)
target_link_libraries(MmdTrial PRIVATE Jolt Bullet275)
endif()
