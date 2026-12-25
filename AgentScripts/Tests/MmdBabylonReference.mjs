// Independent skeletal solve only. No Unity output transforms are used as inputs.
import fs from 'node:fs';
import { Matrix, Vector3 as V, Quaternion as Q } from '@babylonjs/core/Maths/math.vector.pure';
import { MmdRuntimeBone } from 'babylon-mmd/esm/Runtime/mmdRuntimeBone';
import { AppendTransformSolver } from 'babylon-mmd/esm/Runtime/appendTransformSolver';
import { IkSolver } from 'babylon-mmd/esm/Runtime/ikSolver';

const vec = ({ x, y, z }) => new V(x, y, z);
const quat = ({ x, y, z, w }) => new Q(x, y, z, w);
const xyz = ({ x, y, z }) => ({ x, y, z });
function solve(bones, s) {
    const matrices = new Float32Array(16 * bones.length);
    const nodes = bones.map((b, i) => {
        const bind = vec(b.position);
        const rest = b.parent < 0 ? bind : bind.subtract(vec(bones[b.parent].position));
        const linked = {
            rotationQuaternion: quat(s.rotation[i]),
            position: rest.add(vec(s.offset[i])),
            scaling: V.One(),
            getRestMatrix: () => Matrix.Translation(...rest.asArray()),
            getAbsoluteInverseBindMatrix: () => Matrix.Translation(...bind.negate().asArray())
        };
        const node = new MmdRuntimeBone(
            linked,
            {
                name: b.names.local,
                flag: b.flags,
                transformOrder: b.layer,
                axisLimit: b.flags & 1024 ? vec(b.fixedAxis).asArray() : undefined
            },
            matrices,
            i,
            []
        );
        node.morphPositionOffset.copyFrom(vec(s.morphOffset[i]));
        node.morphRotationOffset.copyFrom(quat(s.morphRotation[i]));
        node.enableMorph();
        return node;
    });
    bones.forEach((b, i) => {
        const n = nodes[i];
        if (b.parent >= 0) {
            n.parentBone = nodes[b.parent];
            n.parentBone.childBones.push(n);
        }
        if (b.flags & 768)
            n.appendTransformSolver = new AppendTransformSolver(
                b.flags,
                { ratio: b.inheritWeight },
                nodes[b.inheritParent]
            );
        if (b.flags & 32) {
            const ik = (n.ikSolver = new IkSolver(i, n, nodes[b.target]));
            ik.iteration = b.iterations;
            ik.limitAngle = b.angleLimit;
            for (const l of b.links)
                ik.addIkChain(
                    nodes[l.bone],
                    false,
                    l.limited
                        ? {
                              minimumAngle: vec(l.lower).asArray(),
                              maximumAngle: vec(l.upper).asArray()
                          }
                        : undefined
                );
        }
    });
    for (const n of nodes) n.resetTransformState();
    const order = bones
        .map((_, i) => i)
        .sort((i, j) => (bones[i].flags & 4096) - (bones[j].flags & 4096) || bones[i].layer - bones[j].layer);
    for (const i of order) nodes[i].updateWorldMatrix(false, s.disabled[i] < 0.5);
    const positions = [],
        rotations = [];
    for (const n of nodes) {
        const m = n.getWorldMatrixToRef(Matrix.Identity());
        positions.push(xyz(m.getTranslation()));
        const { x, y, z, w } = Q.FromRotationMatrix(m).normalize();
        rotations.push({ x, y, z, w });
    }
    return { frame: s.frame, positions, rotations };
}
for (const file of process.argv.slice(2)) {
    if (!file.endsWith('.jsonl') || file.endsWith('.reference.jsonl')) throw Error('Expected input .jsonl');
    const [header, ...samples] = fs
        .readFileSync(file, 'utf8')
        .trim()
        .split(/\r?\n/)
        .map((line) => JSON.parse(line));
    const { pmx, vmd, bones } = header;
    const rows = [{ pmx, vmd }, ...samples.map((s) => solve(bones, s))];
    fs.writeFileSync(
        file.replace(/\.jsonl$/, '.babylon.reference.jsonl'),
        rows.map((r) => JSON.stringify(r)).join('\n')
    );
}
