using System;
using System.IO;
using System.Text;
using UnityEngine;
using MMD.Runtime.Assets;
using static MMD.Runtime.Assets.PmxAsset;

namespace MMD.Editor.Readers
{
    public sealed partial class MmdReader
    {
        PmxAsset p;
        Encoding codec;
        string Text()
        {
            var bytes = Bytes(ReadInt32());
            return Decode(codec, bytes, bytes.Length);
        }
        Names Pair() => new Names { local = Text(), english = Text() };
        int Index(int size) => size switch
        {
            1 => ReadSByte(),
            2 => ReadInt16(),
            4 => ReadInt32(),
            _ => throw new InvalidDataException($"Invalid index width {size}")
        };
        int VertexId() => p.vertexSize switch
        {
            1 => ReadByte(),
            2 => ReadUInt16(),
            4 => ReadInt32(),
            _ => throw new InvalidDataException("Invalid vertex width")
        };
        int BoneId() => Index(p.boneSize);
        int BodyId() => Index(p.rigidSize);
        int TextureId() => Index(p.textureSize);

        void Model(PmxAsset model)
        {
            p = model;
            if (Encoding.ASCII.GetString(Bytes(4)) != "PMX ")
                throw new InvalidDataException("Invalid PMX signature");
            p.version = ReadSingle();
            if (p.version != 2f && p.version != 2.1f)
                warnings.Add($"Unknown PMX {p.version}, assuming 2.x layout");
            var globals = ReadByte();
            if (globals < 8)
                throw new InvalidDataException("Short PMX globals");
            p.encoding = ReadByte();
            codec = p.encoding switch
            {
                0 => new UnicodeEncoding(false, false, true),
                1 => new UTF8Encoding(false, true),
                _ => throw new InvalidDataException("Unknown PMX encoding")
            };
            p.extraUVCount = ReadByte();
            if (p.extraUVCount > 4)
                warnings.Add("Non-standard additional UV count");
            p.vertexSize = ReadByte();
            p.textureSize = ReadByte();
            p.materialSize = ReadByte();
            p.boneSize = ReadByte();
            p.morphSize = ReadByte();
            p.rigidSize = ReadByte();
            p.extraGlobals = Bytes(globals - 8);
            if (globals > 8)
                warnings.Add($"Preserved {globals - 8} extra globals");
            p.title = Pair();
            p.comment = Pair();
            int count = ReadInt32();
            if (count < 0 || count > remaining / (38 + 16 * p.extraUVCount))
                throw new InvalidDataException($"Invalid vertex count {count}");
            p.vertices = new Vertex[count];
            p.extraUV = new Vector4[count * p.extraUVCount];
            for (int i = 0; i < count; i++)
                p.vertices[i] = ReadVertex(i);
            p.indices = Rows(Math.Max(1, (int)p.vertexSize), VertexId);
            p.textures = Rows(4, Text);
            p.materials = Rows(84, ReadSurface);
            p.bones = Rows(26, ReadBone);
            p.morphs = Rows(14, ReadMorph);
            p.displays = Rows(13, () => new PmxAsset.Display
            {
                names = Pair(),
                special = ReadByte(),
                elements = Rows(2, () =>
                {
                    var kind = ReadByte();
                    if (kind > 1)
                        throw new InvalidDataException($"Unknown display type {kind}");
                    return new Element { kind = kind, index = kind == 0 ? BoneId() : Index(p.morphSize) };
                })
            });
            p.rigidBodies = Rows(70, () => new Rigid
            {
                names = Pair(),
                bone = BoneId(),
                group = ReadByte(),
                mask = ReadUInt16(),
                shape = ReadByte(),
                size = V3(),
                position = V3(),
                rotation = V3(),
                mass = ReadSingle(),
                linearDamping = ReadSingle(),
                angularDamping = ReadSingle(),
                restitution = ReadSingle(),
                friction = ReadSingle(),
                mode = ReadByte()
            });
            p.joints = Rows(107, () => new PmxAsset.Joint
            {
                names = Pair(),
                type = ReadByte(),
                bodyA = BodyId(),
                bodyB = BodyId(),
                position = V3(),
                rotation = V3(),
                linearLower = V3(),
                linearUpper = V3(),
                angularLower = V3(),
                angularUpper = V3(),
                linearSpring = V3(),
                angularSpring = V3()
            });
            p.hasSoftBodySection = p.version >= 2.1f && remaining >= 4;
            if (p.version >= 2.1f && !p.hasSoftBodySection)
                warnings.Add("Missing soft body count");
            p.softBodies = p.hasSoftBodySection ? Rows(141, ReadSoft) : Array.Empty<Soft>();
        }

        Vertex ReadVertex(int index)
        {
            var v = new Vertex { position = V3(), normal = V3(), uv = V2(), bone1 = -1, bone2 = -1, bone3 = -1 };
            for (int i = 0; i < p.extraUVCount; i++)
                p.extraUV[index * p.extraUVCount + i] = V4();
            v.deform = ReadByte();
            v.bone0 = BoneId();
            switch (v.deform)
            {
                case 0:
                    v.weights.x = 1;
                    break;
                case 1:
                case 3:
                    v.bone1 = BoneId();
                    v.weights.x = ReadSingle();
                    v.weights.y = 1 - v.weights.x;
                    if (v.deform == 3)
                    {
                        v.c = V3();
                        v.r0 = V3();
                        v.r1 = V3();
                    }
                    break;
                case 2:
                case 4:
                    v.bone1 = BoneId();
                    v.bone2 = BoneId();
                    v.bone3 = BoneId();
                    v.weights = V4();
                    break;
                default:
                    throw new InvalidDataException($"Unknown skinning type {v.deform}");
            }
            v.edgeScale = ReadSingle();
            return v;
        }

        Surface ReadSurface()
        {
            var m = new Surface
            {
                names = Pair(),
                diffuse = V4(),
                specular = V3(),
                power = ReadSingle(),
                ambient = V3(),
                flags = ReadByte(),
                edge = V4(),
                edgeSize = ReadSingle(),
                texture = TextureId(),
                sphere = TextureId(),
                sphereMode = ReadByte(),
                sharedToon = ReadByte()
            };
            if (m.sharedToon > 1)
                throw new InvalidDataException("Invalid toon selector");
            m.toon = m.sharedToon == 0 ? TextureId() : ReadByte();
            m.memo = Text();
            m.indexCount = ReadInt32();
            return m;
        }

        Bone ReadBone()
        {
            var b = new Bone
            {
                names = Pair(),
                position = V3(),
                parent = BoneId(),
                layer = ReadInt32(),
                flags = ReadUInt16(),
                tail = -1,
                inheritParent = -1,
                target = -1
            };
            if ((b.flags & 0xc040) != 0)
                warnings.Add($"Unknown bone flags 0x{b.flags:X} at {location}");
            if ((b.flags & 1) != 0)
                b.tail = BoneId();
            else
                b.tailOffset = V3();
            if ((b.flags & 0x300) != 0)
            {
                b.inheritParent = BoneId();
                b.inheritWeight = ReadSingle();
            }
            if ((b.flags & 0x400) != 0)
                b.fixedAxis = V3();
            if ((b.flags & 0x800) != 0)
            {
                b.axisX = V3();
                b.axisZ = V3();
            }
            if ((b.flags & 0x2000) != 0)
                b.externalKey = ReadInt32();
            if ((b.flags & 32) != 0)
            {
                b.target = BoneId();
                b.iterations = ReadInt32();
                b.angleLimit = ReadSingle();
                b.links = Rows(2, () =>
                {
                    var link = new Link { bone = BoneId(), limited = ReadByte() };
                    if (link.limited != 0)
                    {
                        link.lower = V3();
                        link.upper = V3();
                    }
                    return link;
                });
            }
            return b;
        }

        Morph ReadMorph()
        {
            var m = new Morph { names = Pair(), panel = ReadByte(), type = ReadByte() };
            if (m.type > 10)
                throw new InvalidDataException($"Unknown morph type {m.type}");
            m.offsets = Rows(5, () => ReadOffset(m.type));
            return m;
        }

        Offset ReadOffset(byte type)
        {
            switch (type)
            {
                case 0:
                case 9:
                    return new Offset { index = Index(p.morphSize), weight = ReadSingle() };
                case 1:
                    return new Offset { index = VertexId(), translation = V3() };
                case 2:
                    return new Offset { index = BoneId(), translation = V3(), rotation = V4() };
                case 8:
                    return new Offset
                    {
                        index = Index(p.materialSize),
                        operation = ReadByte(),
                        diffuse = V4(),
                        specular = V3(),
                        power = ReadSingle(),
                        ambient = V3(),
                        edge = V4(),
                        edgeSize = ReadSingle(),
                        textureTint = V4(),
                        sphereTint = V4(),
                        toonTint = V4()
                    };
                case 10:
                    return new Offset { index = BodyId(), local = ReadByte(), velocity = V3(), torque = V3() };
                default:
                    return new Offset { index = VertexId(), uv = V4() };
            }
        }

        Soft ReadSoft() => new Soft
        {
            names = Pair(),
            shape = ReadByte(),
            material = Index(p.materialSize),
            group = ReadByte(),
            mask = ReadUInt16(),
            flags = ReadByte(),
            linkDistance = ReadInt32(),
            clusters = ReadInt32(),
            mass = ReadSingle(),
            margin = ReadSingle(),
            aeroModel = ReadInt32(),
            vcf = ReadSingle(),
            dp = ReadSingle(),
            dg = ReadSingle(),
            lf = ReadSingle(),
            pr = ReadSingle(),
            vc = ReadSingle(),
            df = ReadSingle(),
            mt = ReadSingle(),
            chr = ReadSingle(),
            khr = ReadSingle(),
            shr = ReadSingle(),
            ahr = ReadSingle(),
            srhrCl = ReadSingle(),
            skhrCl = ReadSingle(),
            sshrCl = ReadSingle(),
            srSplitCl = ReadSingle(),
            skSplitCl = ReadSingle(),
            ssSplitCl = ReadSingle(),
            vIt = ReadInt32(),
            pIt = ReadInt32(),
            dIt = ReadInt32(),
            cIt = ReadInt32(),
            lst = ReadSingle(),
            ast = ReadSingle(),
            vst = ReadSingle(),
            anchors = Rows(3, () => new Anchor { rigid = BodyId(), vertex = VertexId(), nearMode = ReadByte() }),
            pins = Rows(1, VertexId)
        };
    }
}
