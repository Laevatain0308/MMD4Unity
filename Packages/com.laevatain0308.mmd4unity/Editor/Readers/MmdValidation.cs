using System;
using System.Collections.Generic;
using MMD.Runtime.Assets;

namespace MMD.Editor.Readers
{
    public sealed partial class MmdReader
    {
        // Preserve values even when a producer uses a nonstandard enum or dangling index.
        readonly HashSet<string> reported = new HashSet<string>();
        void Range(string field, int value, int count, int min = 0)
        {
            if ((value < min || value >= count) && reported.Add(field))
                warnings.Add($"Unexpected {field} (first value {value}, expected {min}..{count - 1}). Original values retained.");
        }

        void Validate(VmdAsset v)
        {
            foreach (var c in v.cameras)
            {
                Range("camera perspective", c.perspectiveOff, 2);
                foreach (byte control in c.interpolation)
                    Range("camera curve control", control, 128);
                if ((c.viewAngle == 0 || c.viewAngle >= 180) && reported.Add("camera lens"))
                    warnings.Add($"Camera view angle {c.viewAngle} at frame {c.frame} will be clamped for Unity.");
                if ((!float.IsFinite(c.distance) || !float.IsFinite(c.target.sqrMagnitude) ||
                     !float.IsFinite(c.rotation.sqrMagnitude)) && reported.Add("camera pose"))
                    warnings.Add($"Invalid camera transform at frame {c.frame}. Non-finite samples are ignored.");
            }
            foreach (var s in v.shadows)
                Range("shadow mode", s.mode, 3);
            foreach (var key in v.visibility)
            {
                Range("visibility", key.visible, 2);
                foreach (var ik in key.ik)
                    Range("IK switch", ik.enabled, 2);
            }
        }

        void Validate(PmxAsset m)
        {
            int bones = m.bones.Length, bodies = m.rigidBodies.Length, vertices = m.vertices.Length;
            foreach (var v in m.vertices)
            {
                Range("skin bone", v.bone0, bones, -1);
                Range("skin bone", v.bone1, bones, -1);
                Range("skin bone", v.bone2, bones, -1);
                Range("skin bone", v.bone3, bones, -1);
            }
            foreach (var s in m.materials)
            {
                Range("texture", s.texture, m.textures.Length, -1);
                Range("sphere texture", s.sphere, m.textures.Length, -1);
                Range("sphere mode", s.sphereMode, 4);
                if (s.sharedToon == 0)
                    Range("toon texture", s.toon, m.textures.Length, -1);
                else
                    Range("shared toon", s.toon, 10);
            }
            foreach (var b in m.bones)
            {
                Range("parent", b.parent, bones, -1);
                Range("tail", b.tail, bones, -1);
                Range("inherit parent", b.inheritParent, bones, -1);
                if (b.links == null)
                    continue;
                Range("IK target", b.target, bones);
                foreach (var link in b.links)
                {
                    Range("IK link", link.bone, bones);
                    Range("IK limit", link.limited, 2);
                }
            }
            foreach (var morph in m.morphs)
            {
                Range("morph panel", morph.panel, 5);
                int count = morph.type switch
                {
                    0 or 9 => m.morphs.Length,
                    2 => bones,
                    8 => m.materials.Length,
                    10 => bodies,
                    _ => vertices
                };
                foreach (var offset in morph.offsets)
                {
                    Range("morph reference", offset.index, count, morph.type == 8 ? -1 : 0);
                    if (morph.type == 8)
                        Range("material operation", offset.operation, 2);
                    if (morph.type == 10)
                        Range("impulse local flag", offset.local, 2);
                }
            }
            foreach (var d in m.displays)
            {
                Range("display flag", d.special, 2);
                foreach (var e in d.elements)
                    Range("display reference", e.index, e.kind == 0 ? bones : m.morphs.Length);
            }
            foreach (var r in m.rigidBodies)
            {
                Range("rigid bone", r.bone, bones, -1);
                Range("rigid group", r.group, 16);
                Range("rigid shape", r.shape, 3);
                Range("rigid mode", r.mode, 3);
            }
            foreach (var j in m.joints)
            {
                Range("joint type", j.type, 6);
                Range("joint body", j.bodyA, bodies, -1);
                Range("joint body", j.bodyB, bodies, -1);
            }
            foreach (var s in m.softBodies)
            {
                Range("soft shape", s.shape, 2);
                Range("soft group", s.group, 16);
                Range("soft flags", s.flags, 8);
                Range("soft material", s.material, m.materials.Length);
                Range("aero model", s.aeroModel, 5);
                foreach (var a in s.anchors)
                {
                    Range("anchor body", a.rigid, bodies);
                    Range("anchor vertex", a.vertex, vertices);
                    Range("anchor near mode", a.nearMode, 2);
                }
                foreach (int pin in s.pins)
                    Range("pin", pin, vertices);
            }
        }
    }
}
