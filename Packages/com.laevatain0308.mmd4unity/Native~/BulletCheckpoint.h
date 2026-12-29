#pragma once
#include "BulletWorld.h"
#include <cstdint>
#include <cstring>
#include <cmath>
#include <vector>
#include <unordered_map>

// Compact, bounds-checked, bit-exact binary snapshot of a Bullet 2.75 world.
// Captures rigid body kinematics, btDbvtBroadphase trees/stage lists/counters,
// overlapping pair order, and persistent contact manifolds.
namespace mmd_ckpt {

constexpr uint32_t Magic = 0x43444D4Du; // "MMDC"
constexpr uint32_t Version = 1;

struct Header {
    uint32_t magic, version;
    int32_t bodyCount, jointCount;
    uint64_t solverSeed;
    int32_t stageCurrent, newpairs, fixedleft, pid, cid, gid;
    uint32_t updatesCall, updatesDone;
    float updatesRatio;
    int32_t needCleanup;
    int32_t treeNodes[2], treeLeaves[2];
    uint32_t treeOpath[2];
    int32_t stageCounts[3];
    int32_t pairCount, manifoldCount, contactPointCount;
};

struct BodyRecord {
    float world[12];
    float interp[12];
    float linVel[3], angVel[3], interpLinVel[3], interpAngVel[3];
    float force[3], torque[3];
    float hitFraction;
};

struct NodeRecord {
    float mi[3], mx[3];
    int32_t parent, child0, child1, bodyIdx;
};

struct PairRecord {
    int32_t bodyA, bodyB;
};

struct ManifoldRecord {
    int32_t pairIdx;
    int32_t bodyA, bodyB;
    int32_t numPoints;
};

struct ContactRecord {
    float localA[3], localB[3], worldB[3], worldA[3], normalB[3];
    float distance1, combinedFriction, combinedRestitution;
    int32_t partId0, partId1, index0, index1;
    float appliedImpulse;
    int32_t lateralFrictionInitialized;
    float appliedImpulseLateral1, appliedImpulseLateral2;
    int32_t lifeTime;
    float lateralDir1[3], lateralDir2[3];
};

static inline void pack_vec3(float dst[3], const btVector3 &v) {
    dst[0] = v.x(); dst[1] = v.y(); dst[2] = v.z();
}
static inline btVector3 unpack_vec3(const float src[3]) {
    return btVector3(src[0], src[1], src[2]);
}
static inline void pack_xform(float dst[12], const btTransform &t) {
    const auto &b = t.getBasis();
    for (int r = 0; r < 3; r++) {
        dst[r * 3 + 0] = b[r].x();
        dst[r * 3 + 1] = b[r].y();
        dst[r * 3 + 2] = b[r].z();
    }
    const auto &o = t.getOrigin();
    dst[9] = o.x(); dst[10] = o.y(); dst[11] = o.z();
}
static inline btTransform unpack_xform(const float src[12]) {
    btMatrix3x3 b(src[0], src[1], src[2],
                  src[3], src[4], src[5],
                  src[6], src[7], src[8]);
    return btTransform(b, btVector3(src[9], src[10], src[11]));
}
static inline uint64_t pair_key(int32_t a, int32_t b) {
    return ((uint64_t)(uint32_t)a << 32) | (uint32_t)b;
}

static bool finite_floats(const float *p, size_t n) {
    for (size_t i = 0; i < n; i++)
        if (!std::isfinite(p[i])) return false;
    return true;
}

static bool collect_tree(const btDbvt &tree, const std::unordered_map<const void*, int32_t> &proxy2idx,
                         std::vector<NodeRecord> &out) {
    out.clear();
    if (!tree.m_root) return true;
    std::unordered_map<const btDbvtNode*, int32_t> node2id;
    std::vector<const btDbvtNode*> q;
    q.push_back(tree.m_root);
    node2id[tree.m_root] = 0;
    for (size_t i = 0; i < q.size(); i++) {
        const btDbvtNode *n = q[i];
        if (n->isinternal()) {
            for (int c = 0; c < 2; c++) {
                if (!n->childs[c]) return false;
                if (node2id.find(n->childs[c]) == node2id.end()) {
                    node2id[n->childs[c]] = (int32_t)q.size();
                    q.push_back(n->childs[c]);
                }
            }
        }
    }
    out.resize(q.size());
    for (size_t i = 0; i < q.size(); i++) {
        const btDbvtNode *n = q[i];
        NodeRecord rec{};
        pack_vec3(rec.mi, n->volume.Mins());
        pack_vec3(rec.mx, n->volume.Maxs());
        rec.parent = n->parent ? node2id[n->parent] : -1;
        if (n->isinternal()) {
            rec.child0 = node2id[n->childs[0]];
            rec.child1 = node2id[n->childs[1]];
            rec.bodyIdx = -1;
        } else {
            rec.child0 = rec.child1 = -1;
            auto it = proxy2idx.find(n->data);
            if (it == proxy2idx.end()) return false;
            rec.bodyIdx = it->second;
        }
        out[i] = rec;
    }
    return true;
}

static bool serialize(Bullet &w, std::vector<uint8_t> &out) {
    const int32_t nb = (int32_t)w.bodies.size();
    const int32_t nj = w.world.getNumConstraints();
    std::unordered_map<const void*, int32_t> ptr2idx, proxy2idx;
    ptr2idx.reserve((size_t)nb * 2 + 16);
    proxy2idx.reserve((size_t)nb * 2 + 16);
    std::vector<BodyRecord> bodies(nb);
    for (int32_t i = 0; i < nb; i++) {
        auto *b = w.bodies[i];
        ptr2idx[b] = i;
        proxy2idx[b->getBroadphaseHandle()] = i;
        auto &r = bodies[i];
        pack_xform(r.world, b->getWorldTransform());
        pack_xform(r.interp, b->getInterpolationWorldTransform());
        pack_vec3(r.linVel, b->getLinearVelocity());
        pack_vec3(r.angVel, b->getAngularVelocity());
        pack_vec3(r.interpLinVel, b->getInterpolationLinearVelocity());
        pack_vec3(r.interpAngVel, b->getInterpolationAngularVelocity());
        pack_vec3(r.force, b->getTotalForce());
        pack_vec3(r.torque, b->getTotalTorque());
        r.hitFraction = b->getHitFraction();
    }

    std::vector<NodeRecord> trees[2];
    for (int s = 0; s < 2; s++)
        if (!collect_tree(w.broad.m_sets[s], proxy2idx, trees[s])) return false;

    std::vector<int32_t> stages[3];
    for (int s = 0; s < 3; s++) {
        for (btDbvtProxy *p = w.broad.m_stageRoots[s]; p; p = p->links[1]) {
            auto it = proxy2idx.find(p);
            if (it == proxy2idx.end()) return false;
            stages[s].push_back(it->second);
        }
    }

    auto *pc = w.broad.getOverlappingPairCache();
    int32_t np = pc->getNumOverlappingPairs();
    auto *arr = pc->getOverlappingPairArrayPtr();
    std::vector<PairRecord> pairs;
    pairs.reserve(np);
    std::unordered_map<uint64_t, int32_t> key2pair;
    key2pair.reserve((size_t)np * 2 + 16);
    for (int32_t i = 0; i < np; i++) {
        auto itA = ptr2idx.find(arr[i].m_pProxy0->m_clientObject);
        auto itB = ptr2idx.find(arr[i].m_pProxy1->m_clientObject);
        if (itA == ptr2idx.end() || itB == ptr2idx.end()) return false;
        pairs.push_back({itA->second, itB->second});
        key2pair[pair_key(itA->second, itB->second)] = i;
        key2pair[pair_key(itB->second, itA->second)] = i;
    }

    int32_t nm = w.dispatcher.getNumManifolds();
    std::vector<ManifoldRecord> manifolds;
    manifolds.reserve(nm);
    std::vector<ContactRecord> contacts;
    for (int32_t i = 0; i < nm; i++) {
        btPersistentManifold *m = w.dispatcher.getManifoldByIndexInternal(i);
        auto itA = ptr2idx.find(m->getBody0());
        auto itB = ptr2idx.find(m->getBody1());
        if (itA == ptr2idx.end() || itB == ptr2idx.end()) continue;
        auto itp = key2pair.find(pair_key(itA->second, itB->second));
        if (itp == key2pair.end()) continue;
        int32_t pts = m->getNumContacts();
        if (pts < 0 || pts > MANIFOLD_CACHE_SIZE) return false;
        manifolds.push_back({itp->second, itA->second, itB->second, pts});
        for (int32_t k = 0; k < pts; k++) {
            const btManifoldPoint &cp = m->getContactPoint(k);
            ContactRecord cr{};
            pack_vec3(cr.localA, cp.m_localPointA);
            pack_vec3(cr.localB, cp.m_localPointB);
            pack_vec3(cr.worldB, cp.m_positionWorldOnB);
            pack_vec3(cr.worldA, cp.m_positionWorldOnA);
            pack_vec3(cr.normalB, cp.m_normalWorldOnB);
            cr.distance1 = cp.m_distance1;
            cr.combinedFriction = cp.m_combinedFriction;
            cr.combinedRestitution = cp.m_combinedRestitution;
            cr.partId0 = cp.m_partId0;
            cr.partId1 = cp.m_partId1;
            cr.index0 = cp.m_index0;
            cr.index1 = cp.m_index1;
            cr.appliedImpulse = cp.m_appliedImpulse;
            cr.lateralFrictionInitialized = cp.m_lateralFrictionInitialized ? 1 : 0;
            cr.appliedImpulseLateral1 = cp.m_appliedImpulseLateral1;
            cr.appliedImpulseLateral2 = cp.m_appliedImpulseLateral2;
            cr.lifeTime = cp.m_lifeTime;
            if (cp.m_lateralFrictionInitialized) {
                pack_vec3(cr.lateralDir1, cp.m_lateralFrictionDir1);
                pack_vec3(cr.lateralDir2, cp.m_lateralFrictionDir2);
            }
            contacts.push_back(cr);
        }
    }

    Header h{};
    h.magic = Magic;
    h.version = Version;
    h.bodyCount = nb;
    h.jointCount = nj;
    h.solverSeed = (uint64_t)w.solver.getRandSeed();
    h.stageCurrent = w.broad.m_stageCurrent;
    h.newpairs = w.broad.m_newpairs;
    h.fixedleft = w.broad.m_fixedleft;
    h.pid = w.broad.m_pid;
    h.cid = w.broad.m_cid;
    h.gid = w.broad.m_gid;
    h.updatesCall = w.broad.m_updates_call;
    h.updatesDone = w.broad.m_updates_done;
    h.updatesRatio = w.broad.m_updates_ratio;
    h.needCleanup = w.broad.m_needcleanup ? 1 : 0;
    for (int s = 0; s < 2; s++) {
        h.treeNodes[s] = (int32_t)trees[s].size();
        h.treeLeaves[s] = w.broad.m_sets[s].m_leaves;
        h.treeOpath[s] = w.broad.m_sets[s].m_opath;
    }
    for (int s = 0; s < 3; s++) h.stageCounts[s] = (int32_t)stages[s].size();
    h.pairCount = (int32_t)pairs.size();
    h.manifoldCount = (int32_t)manifolds.size();
    h.contactPointCount = (int32_t)contacts.size();

    size_t total = sizeof(Header)
        + bodies.size() * sizeof(BodyRecord)
        + (trees[0].size() + trees[1].size()) * sizeof(NodeRecord)
        + (stages[0].size() + stages[1].size() + stages[2].size()) * sizeof(int32_t)
        + pairs.size() * sizeof(PairRecord)
        + manifolds.size() * sizeof(ManifoldRecord)
        + contacts.size() * sizeof(ContactRecord);

    out.resize(total);
    uint8_t *dst = out.data();
    auto emit = [&](const void *src, size_t n) {
        if (n) { std::memcpy(dst, src, n); dst += n; }
    };
    emit(&h, sizeof(h));
    emit(bodies.data(), bodies.size() * sizeof(BodyRecord));
    for (int s = 0; s < 2; s++) emit(trees[s].data(), trees[s].size() * sizeof(NodeRecord));
    for (int s = 0; s < 3; s++) emit(stages[s].data(), stages[s].size() * sizeof(int32_t));
    emit(pairs.data(), pairs.size() * sizeof(PairRecord));
    emit(manifolds.data(), manifolds.size() * sizeof(ManifoldRecord));
    emit(contacts.data(), contacts.size() * sizeof(ContactRecord));
    return true;
}

static bool valid_tree(const NodeRecord *nodes, int32_t count, int32_t nb, std::vector<uint8_t> &leafSeen) {
    if (count == 0) return true;
    if (count < 0 || count > nb * 4 + 16) return false;
    for (int32_t i = 0; i < count; i++) {
        const auto &n = nodes[i];
        if (!finite_floats(n.mi, 3) || !finite_floats(n.mx, 3)) return false;
        if (i == 0 ? n.parent != -1 : (n.parent < 0 || n.parent >= count)) return false;
        if (n.bodyIdx >= 0) {
            if (n.bodyIdx >= nb || n.child0 != -1 || n.child1 != -1) return false;
            if (leafSeen[n.bodyIdx]) return false;
            leafSeen[n.bodyIdx] = 1;
        } else {
            if (n.bodyIdx != -1 || n.child0 < 0 || n.child0 >= count || n.child1 < 0 || n.child1 >= count ||
                n.child0 == i || n.child1 == i || n.child0 == n.child1) return false;
            if (nodes[n.child0].parent != i || nodes[n.child1].parent != i) return false;
        }
    }
    // Verify reachability and acyclicity from root 0.
    std::vector<uint8_t> visited(count, 0);
    std::vector<int32_t> stack;
    stack.reserve(count);
    stack.push_back(0);
    visited[0] = 1;
    int32_t seenCount = 0;
    while (!stack.empty()) {
        int32_t id = stack.back();
        stack.pop_back();
        seenCount++;
        const auto &n = nodes[id];
        if (n.bodyIdx < 0) {
            if (visited[n.child0] || visited[n.child1]) return false;
            visited[n.child0] = 1;
            visited[n.child1] = 1;
            stack.push_back(n.child0);
            stack.push_back(n.child1);
        }
    }
    return seenCount == count;
}

static bool deserialize(Bullet &w, const uint8_t *data, size_t size, Pose *out) {
    if (!data || size < sizeof(Header)) return false;
    const uint8_t *cur = data, *end = data + size;
    auto take = [&](void *dst, size_t n) -> bool {
        if (n > (size_t)(end - cur)) return false;
        if (n) std::memcpy(dst, cur, n);
        cur += n;
        return true;
    };
    Header h{};
    if (!take(&h, sizeof(h))) return false;
    const int32_t nb = (int32_t)w.bodies.size();
    const int32_t nj = w.world.getNumConstraints();
    if (h.magic != Magic || h.version != Version || h.bodyCount != nb || h.jointCount != nj) return false;
    if (h.stageCurrent < 0 || h.stageCurrent >= btDbvtBroadphase::STAGECOUNT) return false;
    if (h.pairCount < 0 || h.manifoldCount < 0 || h.contactPointCount < 0) return false;
    if (h.treeNodes[0] < 0 || h.treeNodes[1] < 0) return false;
    if (h.stageCounts[0] < 0 || h.stageCounts[1] < 0 || h.stageCounts[2] < 0) return false;
    if ((int64_t)h.stageCounts[0] + h.stageCounts[1] + h.stageCounts[2] != nb) return false;

    std::vector<BodyRecord> bodies(nb);
    if (!take(bodies.data(), bodies.size() * sizeof(BodyRecord))) return false;
    std::vector<NodeRecord> trees[2];
    for (int s = 0; s < 2; s++) {
        if (h.treeNodes[s] > nb * 4 + 16) return false;
        trees[s].resize(h.treeNodes[s]);
        if (!take(trees[s].data(), trees[s].size() * sizeof(NodeRecord))) return false;
    }
    std::vector<int32_t> stages[3];
    for (int s = 0; s < 3; s++) {
        stages[s].resize(h.stageCounts[s]);
        if (!take(stages[s].data(), stages[s].size() * sizeof(int32_t))) return false;
    }
    const int64_t maxPairs = (int64_t)nb * (nb - 1) / 2 + nb;
    if (h.pairCount > maxPairs || h.manifoldCount > maxPairs ||
        h.contactPointCount > (int64_t)h.manifoldCount * MANIFOLD_CACHE_SIZE)
        return false;
    std::vector<PairRecord> pairs(h.pairCount);
    if (!take(pairs.data(), pairs.size() * sizeof(PairRecord))) return false;
    std::vector<ManifoldRecord> manifolds(h.manifoldCount);
    if (!take(manifolds.data(), manifolds.size() * sizeof(ManifoldRecord))) return false;
    std::vector<ContactRecord> contacts(h.contactPointCount);
    if (!take(contacts.data(), contacts.size() * sizeof(ContactRecord))) return false;
    if (cur != end) return false;

    for (const auto &r : bodies) {
        if (!finite_floats(r.world, 12) || !finite_floats(r.interp, 12) ||
            !finite_floats(r.linVel, 3) || !finite_floats(r.angVel, 3) ||
            !finite_floats(r.interpLinVel, 3) || !finite_floats(r.interpAngVel, 3) ||
            !finite_floats(r.force, 3) || !finite_floats(r.torque, 3) || !std::isfinite(r.hitFraction))
            return false;
    }
    std::vector<uint8_t> leafSeen(nb, 0);
    for (int s = 0; s < 2; s++)
        if (!valid_tree(trees[s].data(), h.treeNodes[s], nb, leafSeen)) return false;
    for (int32_t i = 0; i < nb; i++) if (!leafSeen[i]) return false;

    std::vector<uint8_t> stageSeen(nb, 0);
    for (int s = 0; s < 3; s++) {
        for (int32_t idx : stages[s]) {
            if (idx < 0 || idx >= nb || stageSeen[idx]) return false;
            stageSeen[idx] = 1;
        }
    }
    for (const auto &p : pairs)
        if (p.bodyA < 0 || p.bodyA >= nb || p.bodyB < 0 || p.bodyB >= nb || p.bodyA == p.bodyB) return false;
    int64_t ptSum = 0;
    for (const auto &m : manifolds) {
        if (m.pairIdx < 0 || m.pairIdx >= h.pairCount ||
            m.bodyA < 0 || m.bodyA >= nb || m.bodyB < 0 || m.bodyB >= nb ||
            m.numPoints < 0 || m.numPoints > MANIFOLD_CACHE_SIZE) return false;
        ptSum += m.numPoints;
    }
    if (ptSum != h.contactPointCount) return false;

    w.solver.setRandSeed((unsigned long)h.solverSeed);
    std::vector<btDbvtProxy*> proxies(nb);
    std::unordered_map<const void*, int32_t> ptr2idx;
    ptr2idx.reserve((size_t)nb * 2 + 16);
    for (int32_t i = 0; i < nb; i++) {
        auto *b = w.bodies[i];
        ptr2idx[b] = i;
        proxies[i] = static_cast<btDbvtProxy*>(b->getBroadphaseHandle());
        const auto &r = bodies[i];
        b->setCenterOfMassTransform(unpack_xform(r.world));
        b->setInterpolationWorldTransform(unpack_xform(r.interp));
        b->setHitFraction(r.hitFraction);
        b->setLinearVelocity(unpack_vec3(r.linVel));
        b->setAngularVelocity(unpack_vec3(r.angVel));
        b->setInterpolationLinearVelocity(unpack_vec3(r.interpLinVel));
        b->setInterpolationAngularVelocity(unpack_vec3(r.interpAngVel));
        b->clearForces();
        b->applyCentralForce(unpack_vec3(r.force));
        b->applyTorque(unpack_vec3(r.torque));
    }

    auto *pc = static_cast<btHashedOverlappingPairCache*>(w.broad.getOverlappingPairCache());
    while (pc->getNumOverlappingPairs() > 0) {
        auto &pr = pc->getOverlappingPairArrayPtr()[pc->getNumOverlappingPairs() - 1];
        pc->removeOverlappingPair(pr.m_pProxy0, pr.m_pProxy1, &w.dispatcher);
    }

    for (int s = 0; s < 2; s++) {
        auto &tree = w.broad.m_sets[s];
        tree.clear();
        tree.m_leaves = h.treeLeaves[s];
        tree.m_opath = h.treeOpath[s];
        if (!trees[s].empty()) {
            std::vector<btDbvtNode*> nodes(trees[s].size());
            for (size_t i = 0; i < trees[s].size(); i++) {
                auto *n = new(btAlignedAlloc(sizeof(btDbvtNode), 16)) btDbvtNode();
                std::memset(n, 0, sizeof(btDbvtNode));
                n->volume = btDbvtVolume::FromMM(unpack_vec3(trees[s][i].mi), unpack_vec3(trees[s][i].mx));
                nodes[i] = n;
            }
            for (size_t i = 0; i < trees[s].size(); i++) {
                const auto &nr = trees[s][i];
                auto *n = nodes[i];
                n->parent = nr.parent >= 0 ? nodes[nr.parent] : nullptr;
                if (nr.bodyIdx >= 0) {
                    n->childs[0] = n->childs[1] = nullptr;
                    n->data = proxies[nr.bodyIdx];
                    proxies[nr.bodyIdx]->leaf = n;
                } else {
                    n->childs[0] = nodes[nr.child0];
                    n->childs[1] = nodes[nr.child1];
                }
            }
            tree.m_root = nodes[0];
        }
    }

    for (int s = 0; s < 3; s++) {
        w.broad.m_stageRoots[s] = nullptr;
        btDbvtProxy *prev = nullptr;
        for (int32_t idx : stages[s]) {
            btDbvtProxy *p = proxies[idx];
            p->stage = s;
            p->links[0] = prev;
            p->links[1] = nullptr;
            if (prev) prev->links[1] = p;
            else w.broad.m_stageRoots[s] = p;
            prev = p;
        }
    }
    w.broad.m_stageCurrent = h.stageCurrent;
    w.broad.m_newpairs = h.newpairs;
    w.broad.m_fixedleft = h.fixedleft;
    w.broad.m_pid = h.pid;
    w.broad.m_cid = h.cid;
    w.broad.m_gid = h.gid;
    w.broad.m_updates_call = h.updatesCall;
    w.broad.m_updates_done = h.updatesDone;
    w.broad.m_updates_ratio = h.updatesRatio;
    w.broad.m_needcleanup = h.needCleanup != 0;

    for (const auto &p : pairs)
        pc->addOverlappingPair(proxies[p.bodyA], proxies[p.bodyB]);

    std::unordered_map<uint64_t, btBroadphasePair*> pairMap;
    pairMap.reserve((size_t)pc->getNumOverlappingPairs() * 2 + 16);
    for (int i = 0; i < pc->getNumOverlappingPairs(); i++) {
        auto *pr = &pc->getOverlappingPairArrayPtr()[i];
        int32_t a = ptr2idx[pr->m_pProxy0->m_clientObject];
        int32_t b = ptr2idx[pr->m_pProxy1->m_clientObject];
        pairMap[pair_key(a, b)] = pr;
        pairMap[pair_key(b, a)] = pr;
    }

    auto &dispatchInfo = w.world.getDispatchInfo();
    std::unordered_map<uint64_t, int32_t> manIdx;
    manIdx.reserve(manifolds.size() * 2 + 16);
    std::vector<int32_t> manContactOffsets(manifolds.size());
    int32_t offset = 0;
    for (size_t i = 0; i < manifolds.size(); i++) {
        manContactOffsets[i] = offset;
        offset += manifolds[i].numPoints;
        manIdx[pair_key(manifolds[i].bodyA, manifolds[i].bodyB)] = (int32_t)i;
        auto *pr = pairMap[pair_key(manifolds[i].bodyA, manifolds[i].bodyB)];
        if (!pr) continue;
        auto *col0 = static_cast<btCollisionObject*>(pr->m_pProxy0->m_clientObject);
        auto *col1 = static_cast<btCollisionObject*>(pr->m_pProxy1->m_clientObject);
        if (!pr->m_algorithm) pr->m_algorithm = w.dispatcher.findAlgorithm(col0, col1);
        if (pr->m_algorithm) {
            btManifoldResult res(col0, col1);
            pr->m_algorithm->processCollision(col0, col1, dispatchInfo, &res);
        }
    }

    int nm = w.dispatcher.getNumManifolds();
    for (int i = 0; i < nm; i++) {
        btPersistentManifold *m = w.dispatcher.getManifoldByIndexInternal(i);
        int32_t a = ptr2idx[m->getBody0()], b = ptr2idx[m->getBody1()];
        auto it = manIdx.find(pair_key(a, b));
        if (it != manIdx.end()) {
            int32_t mi = it->second;
            int32_t npts = manifolds[mi].numPoints;
            btManifoldPoint pts[MANIFOLD_CACHE_SIZE];
            for (int32_t k = 0; k < npts; k++) {
                const auto &cr = contacts[manContactOffsets[mi] + k];
                btManifoldPoint &cp = pts[k];
                cp.m_localPointA = unpack_vec3(cr.localA);
                cp.m_localPointB = unpack_vec3(cr.localB);
                cp.m_positionWorldOnB = unpack_vec3(cr.worldB);
                cp.m_positionWorldOnA = unpack_vec3(cr.worldA);
                cp.m_normalWorldOnB = unpack_vec3(cr.normalB);
                cp.m_distance1 = cr.distance1;
                cp.m_combinedFriction = cr.combinedFriction;
                cp.m_combinedRestitution = cr.combinedRestitution;
                cp.m_partId0 = cr.partId0;
                cp.m_partId1 = cr.partId1;
                cp.m_index0 = cr.index0;
                cp.m_index1 = cr.index1;
                cp.m_userPersistentData = nullptr;
                cp.m_appliedImpulse = cr.appliedImpulse;
                cp.m_lateralFrictionInitialized = cr.lateralFrictionInitialized != 0;
                cp.m_appliedImpulseLateral1 = cr.appliedImpulseLateral1;
                cp.m_appliedImpulseLateral2 = cr.appliedImpulseLateral2;
                cp.m_lifeTime = cr.lifeTime;
                cp.m_lateralFrictionDir1 = unpack_vec3(cr.lateralDir1);
                cp.m_lateralFrictionDir2 = unpack_vec3(cr.lateralDir2);
            }
            m->setRawPoints(npts, pts);
        } else {
            m->setRawPoints(0, nullptr);
        }
    }

    if (out) {
        for (int32_t i = 0; i < nb; i++) {
            auto t = w.bodies[i]->getWorldTransform();
            auto p = t.getOrigin(); auto q = t.getRotation();
            out[i] = {p.x(), p.y(), p.z(), q.x(), q.y(), q.z(), q.w()};
            if (!std::isfinite(out[i].x) || !std::isfinite(out[i].y) || !std::isfinite(out[i].z) ||
                !std::isfinite(out[i].qx) || !std::isfinite(out[i].qy) || !std::isfinite(out[i].qz) ||
                !std::isfinite(out[i].qw)) return false;
        }
    }
    return true;
}

} // namespace mmd_ckpt
