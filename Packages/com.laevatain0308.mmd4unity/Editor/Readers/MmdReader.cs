using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using MMD.Runtime.Assets;
using MMD.Runtime.Naming;
using MMD.Editor.Naming;
using static MMD.Runtime.Assets.VmdAsset;

namespace MMD.Editor.Readers
{
    public sealed partial class MmdReader : BinaryReader
    {
        readonly List<string> warnings = new List<string>();
        int remaining => (int)(BaseStream.Length - BaseStream.Position);
        string location => $"0x{BaseStream.Position:X}";

        MmdReader(byte[] data) : base(new MemoryStream(data, false)) { }

        public static T Parse<T>(byte[] data, VmdEncoding encoding = VmdEncoding.CP932, bool fullIkNames = false) where T : MmdAsset
        {
            using var reader = new MmdReader(data);
            var asset = ScriptableObject.CreateInstance<T>();
            asset.source = data;
            asset.sourceBytes = data.Length;
            try
            {
                if (asset is PmxAsset p)
                {
                    reader.Model(p);
                    reader.Validate(p);
                    MmdNames.Model(p);
                    p.vertexCount = p.vertices.Length;
                    p.indexCount = p.indices.Length;
                    p.displayCount = p.displays.Length;
                    p.textureCount = p.textures.Length;
                }
                else if (asset is VmdAsset v)
                {
                    var codec = new MmdNameCodec((int)encoding);
                    reader.Motion(v, codec);
                    reader.Validate(v);
                    MmdNames.Motion(v, codec, fullIkNames);
                    v.cameraCount = v.cameras.Length;
                    v.cameraOrder = Enumerable.Range(0, v.cameraCount).OrderBy(i => v.cameras[i].frame).ToArray();
                    for (int i = 0; i < v.cameraCount; i++)
                    {
                        ref var key = ref v.cameras[i];
                        var block = key.interpolation;
                        key.x = Curve.Camera(block, 0);
                        key.y = Curve.Camera(block, 4);
                        key.z = Curve.Camera(block, 8);
                        key.r = Curve.Camera(block, 12);
                        key.d = Curve.Camera(block, 16);
                        key.fov = Curve.Camera(block, 20);
                        v.cameraLastFrame = Math.Max(v.cameraLastFrame, key.frame);
                    }
                    v.lightCount = v.lights.Length;
                    v.shadowCount = v.shadows.Length;
                    v.visibilityOrder = Enumerable.Range(0, v.visibility.Length).OrderBy(i => v.visibility[i].frame).ToArray();
                    for (int i = 0; i < v.bones.Length; i++)
                    {
                        ref var k = ref v.bones[i];
                        k.x = new Curve(k.interpolation, 0);
                        k.y = new Curve(k.interpolation, 16);
                        k.z = new Curve(k.interpolation, 32);
                        k.r = new Curve(k.interpolation, 48);
                        v.lastFrame = Math.Max(v.lastFrame, k.frame);
                    }
                    foreach (var k in v.morphs)
                        v.lastFrame = Math.Max(v.lastFrame, k.frame);
                    foreach (var k in v.visibility)
                        v.lastFrame = Math.Max(v.lastFrame, k.frame);
                }
                else
                    throw new ArgumentException(typeof(T).Name);
            }
            catch (Exception e) when (e is EndOfStreamException || e is InvalidDataException)
            {
                reader.warnings.Add($"Incomplete import at {reader.location}: {e.Message}");
            }
            asset.parsedBytes = (int)reader.BaseStream.Position;
            asset.unknownTail = reader.ReadBytes(reader.remaining);
            if (asset.unknownTail.Length > 0)
                reader.warnings.Add($"Skipped {asset.unknownTail.Length} unknown bytes at {asset.parsedBytes}.");
            asset.warnings = reader.warnings.ToArray();
            return asset;
        }

        byte[] Bytes(int length)
        {
            if (length < 0 || length > remaining)
                throw new InvalidDataException($"Invalid byte length {length}");
            return ReadBytes(length);
        }

        T[] Rows<T>(int minimum, Func<T> read)
        {
            int count = ReadInt32();
            if (count < 0 || count > remaining / minimum)
                throw new InvalidDataException($"Invalid {typeof(T).Name} count {count}");
            var rows = new T[count];
            for (int i = 0; i < count; i++)
                rows[i] = read();
            return rows;
        }

        Vector2 V2() => new Vector2(ReadSingle(), ReadSingle());
        Vector3 V3() => new Vector3(ReadSingle(), ReadSingle(), ReadSingle());
        Vector4 V4() => new Vector4(ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());

        string Decode(Encoding codec, byte[] data, int length)
        {
            try
            {
                return codec.GetString(data, 0, length);
            }
            catch (DecoderFallbackException)
            {
                warnings.Add($"Invalid {codec.WebName} before {location}, see source file.");
                return Encoding.GetEncoding(codec.CodePage).GetString(data, 0, length);
            }
        }

        void Motion(VmdAsset v, MmdNameCodec codec)
        {
            int invalidNames = 0;
            string Fixed(int size)
            {
                if (remaining < size)
                    throw new EndOfStreamException();
                var field = v.source.AsSpan((int)BaseStream.Position, size);
                BaseStream.Position += size;
                int end = field.IndexOf((byte)0);
                string text = codec.Decode(end < 0 ? field : field.Slice(0, end), out bool valid);
                if (!valid || (end == 0 && field.Length > 1 && field[1] != 0))
                    invalidNames++;
                return text;
            }
            v.signature = Fixed(30);
            v.version = v.signature switch
            {
                "Vocaloid Motion Data file" => 1,
                "Vocaloid Motion Data 0002" => 2,
                _ => throw new InvalidDataException("Unknown VMD header")
            };
            v.model = Fixed(v.version == 1 ? 10 : 20);

            T[] Section<T>(int size, Func<T> read)
            {
                if (remaining < 4)
                    return Array.Empty<T>();
                var rows = Rows(size, read);
                v.sections++;
                return rows;
            }
            v.bones = Section(111, () => new BoneKey
            {
                bone = Fixed(15),
                frame = ReadUInt32(),
                translation = V3(),
                rotation = V4(),
                interpolation = Bytes(64)
            });
            v.morphs = Section(23, () => new MorphKey { morph = Fixed(15), frame = ReadUInt32(), weight = ReadSingle() });
            v.cameras = Section(61, () => new CameraKey
            {
                frame = ReadUInt32(),
                distance = ReadSingle(),
                target = V3(),
                rotation = V3(),
                interpolation = Bytes(24),
                viewAngle = ReadUInt32(),
                perspectiveOff = ReadByte()
            });
            v.lights = Section(28, () => new LightKey { frame = ReadUInt32(), color = V3(), direction = V3() });
            v.shadows = Section(9, () => new ShadowKey { frame = ReadUInt32(), mode = ReadByte(), distance = ReadSingle() });
            v.visibility = Section(9, () => new VisibilityKey
            {
                frame = ReadUInt32(),
                visible = ReadByte(),
                ikOffset = (int)BaseStream.Position + 4,
                ik = Rows(21, () => new Switch { bone = Fixed(20), enabled = ReadByte() })
            });
            if (invalidNames > 0)
                warnings.Add($"{invalidNames} invalid encoded or leading-NUL fields. See source file.");
            if (v.sections == 0)
                warnings.Add("No VMD frame sections.");
        }
    }
}
