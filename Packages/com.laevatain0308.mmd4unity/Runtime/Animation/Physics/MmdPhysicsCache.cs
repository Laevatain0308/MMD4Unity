using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Timeline;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    // Content-addressed, chunked L2 disk store for derived physics pose caches.
    // Files live in Library/MMD/PhysicsCache/<hash>/ (or temporaryCachePath in builds)
    // and can be deleted or regenerated at any time without affecting authored assets.
    sealed class MmdPhysicsCache
    {
        public const int ChunkFrames = 120; // 2.0 s at 60 Hz
        const uint Magic = 0x50444D4D;      // "MMDP"
        const uint CheckpointMagic = 0x43444D4D; // "MMDC"
        const uint FormatVersion = 3;
        const uint CheckpointVersion = 1;
        public const int HeaderBytes = 24;

        [StructLayout(LayoutKind.Sequential)]
        struct ChunkHeader
        {
            public uint magic;
            public uint version;
            public int frameBytes;
            public int chunkIndex;
            public int frameCount;
            public uint checksum;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CheckpointHeader
        {
            public uint magic;
            public uint version;
            public int chunkIndex;
            public int frameIndex;
            public int payloadBytes;
            public uint checksum;
        }

        sealed class PmxHashEntry
        {
            public PmxAsset.Bone[] bones;
            public PmxAsset.Joint[] joints;
            public PmxAsset.Morph[] morphs;
            public string[] boneNames, morphNames;
            public byte[] digest;
        }
        sealed class VmdHashEntry
        {
            public VmdAsset.BoneKey[] bones;
            public VmdAsset.MorphKey[] morphs;
            public VmdAsset.VisibilityKey[] visibility;
            public VmdAsset.Track[] morphTracks, ikTracks;
            public byte[] digest;
        }

        static readonly ConditionalWeakTable<PmxAsset.Rigid[], PmxHashEntry> PmxHashes = new();
        static readonly ConditionalWeakTable<VmdAsset.Track[], VmdHashEntry> VmdHashes = new();

        public readonly string DirectoryPath;
        public readonly int FrameBytes;
        readonly int lastFrame;

        public static string RootDirectory
        {
            get
            {
#if UNITY_EDITOR
                return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "MMD", "PhysicsCache"));
#else
                return Path.Combine(Application.temporaryCachePath, "MMD", "PhysicsCache");
#endif
            }
        }

        public MmdPhysicsCache(string hash, int frameBytes, int last, string root)
        {
            DirectoryPath = Path.Combine(root ?? RootDirectory, hash);
            FrameBytes = frameBytes;
            lastFrame = last;
        }

        string ChunkPath(int chunkIndex) => Path.Combine(DirectoryPath, $"chunk_{chunkIndex:D4}.bin");
        string CheckpointPath(int chunkIndex) => Path.Combine(DirectoryPath, $"ckpt_{chunkIndex:D4}.bin");

        // Exact-size leases avoid rounding e.g. a 710 KiB chunk up to a 1 MiB bucket.
        // Only the populated prefix of a leased array may be read or persisted.
        const int PoolLimit = 8 * 1024 * 1024;
        static readonly List<byte[]> FreeBuffers = new();
        static int pooledBytes;

        public byte[] RentChunk()
        {
            int size = checked(ChunkFrames * FrameBytes);
            lock (FreeBuffers)
            {
                for (int i = FreeBuffers.Count - 1; i >= 0; i--)
                {
                    var buffer = FreeBuffers[i];
                    if (buffer.Length != size) continue;
                    FreeBuffers.RemoveAt(i);
                    pooledBytes -= size;
                    return buffer;
                }
            }
            return new byte[size];
        }

        public static void ReturnChunk(ref byte[] buffer)
        {
            var item = buffer;
            buffer = null;
            if (item == null || item.Length > PoolLimit) return;
            lock (FreeBuffers)
            {
                while (pooledBytes + item.Length > PoolLimit || FreeBuffers.Count >= 16)
                {
                    pooledBytes -= FreeBuffers[0].Length;
                    FreeBuffers.RemoveAt(0);
                }
                FreeBuffers.Add(item);
                pooledBytes += item.Length;
            }
        }

        // Serialize competing replacements of the same path without a global I/O lock.
        static readonly object[] WriteGates = MakeWriteGates();
        static object[] MakeWriteGates()
        {
            var gates = new object[64];
            for (int i = 0; i < gates.Length; i++) gates[i] = new object();
            return gates;
        }

        static readonly uint[] CrcTable = BuildCrcTable();
        public string WriteError { get; private set; }

        static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint value = i;
                for (int j = 0; j < 8; j++)
                    value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xedb88320u);
                table[i] = value;
            }
            return table;
        }

        static uint Checksum(ReadOnlySpan<byte> data)
        {
            uint crc = uint.MaxValue;
            foreach (byte b in data) crc = CrcTable[(byte)(crc ^ b)] ^ (crc >> 8);
            return ~crc;
        }

        // A longer chunk can supersede a shorter one only after full validation.
        public int ReadChunk(int index, ref byte[] buffer, int minimum = 1)
        {
            string path = ChunkPath(index);
            if (!File.Exists(path)) return 0;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                Span<byte> bytes = stackalloc byte[HeaderBytes];
                if (ReadExact(stream, bytes) != HeaderBytes) return 0;
                var h = MemoryMarshal.Read<ChunkHeader>(bytes);
                if (h.magic != Magic || h.version != FormatVersion || h.frameBytes != FrameBytes ||
                    h.chunkIndex != index || h.frameCount < minimum ||
                    h.frameCount > Math.Min(ChunkFrames, lastFrame - index * ChunkFrames + 1)) return 0;
                int size = h.frameCount * FrameBytes;
                if (stream.Length != HeaderBytes + size) return 0;
                buffer ??= RentChunk();
                var payload = buffer.AsSpan(0, size);
                return ReadExact(stream, payload) == size && Checksum(payload) == h.checksum ? h.frameCount : 0;
            }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }

        public bool WriteChunk(int index, byte[] data, int count, ref byte[] scratch, out long writtenBytes)
        {
            writtenBytes = 0;
            string path = ChunkPath(index);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            lock (WriteGates[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % WriteGates.Length])
            {
                try
                {
                    // A shorter file will be replaced regardless of checksum.
                    int existing = ReadChunk(index, ref scratch, count);
                    if (existing >= count)
                    {
                        writtenBytes = HeaderBytes + existing * (long)FrameBytes;
                        return true;
                    }
                    Directory.CreateDirectory(DirectoryPath);
                    var payload = data.AsSpan(0, count * FrameBytes);
                    var header = new ChunkHeader
                    {
                        magic = Magic, version = FormatVersion, frameBytes = FrameBytes,
                        chunkIndex = index, frameCount = count, checksum = Checksum(payload)
                    };
                    Span<byte> bytes = stackalloc byte[HeaderBytes];
                    MemoryMarshal.Write(bytes, ref header);
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(bytes);
                        stream.Write(payload);
                    }
                    if (File.Exists(path)) File.Replace(temp, path, null, true);
                    else File.Move(temp, path);
                    writtenBytes = HeaderBytes + payload.Length;
                    return true;
                }
                catch (Exception e)
                {
                    WriteError = e.Message;
                    try { File.Delete(temp); } catch { }
                    return false;
                }
            }
        }

        // Checkpoints exist only at full chunk boundaries. The CRC covers the
        // payload, so validate the redundant header frame independently.
        bool IsBoundary(int chunk, int frame) =>
            chunk >= 0 && frame <= lastFrame && frame == ((long)chunk + 1) * ChunkFrames - 1;

        public int ReadCheckpoint(int chunkIndex, out int frameIndex, ref byte[] buffer)
        {
            frameIndex = -1;
            string path = CheckpointPath(chunkIndex);
            if (!File.Exists(path)) return 0;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                Span<byte> bytes = stackalloc byte[HeaderBytes];
                if (ReadExact(stream, bytes) != HeaderBytes) return 0;
                var h = MemoryMarshal.Read<CheckpointHeader>(bytes);
                if (h.magic != CheckpointMagic || h.version != CheckpointVersion ||
                    h.chunkIndex != chunkIndex || !IsBoundary(chunkIndex, h.frameIndex) ||
                    h.payloadBytes <= 0 || stream.Length != HeaderBytes + (long)h.payloadBytes)
                    return 0;
                if (buffer == null || buffer.Length < h.payloadBytes) buffer = new byte[h.payloadBytes];
                var payload = buffer.AsSpan(0, h.payloadBytes);
                if (ReadExact(stream, payload) != h.payloadBytes || Checksum(payload) != h.checksum) return 0;
                frameIndex = h.frameIndex;
                return h.payloadBytes;
            }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }

        public bool WriteCheckpoint(int chunkIndex, int frameIndex, byte[] data, int length, out long writtenBytes)
        {
            writtenBytes = 0;
            if (!IsBoundary(chunkIndex, frameIndex) || data == null || length <= 0 || length > data.Length) return false;
            string path = CheckpointPath(chunkIndex);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            lock (WriteGates[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % WriteGates.Length])
            {
                try
                {
                    Directory.CreateDirectory(DirectoryPath);
                    var payload = data.AsSpan(0, length);
                    var header = new CheckpointHeader
                    {
                        magic = CheckpointMagic, version = CheckpointVersion,
                        chunkIndex = chunkIndex, frameIndex = frameIndex,
                        payloadBytes = length, checksum = Checksum(payload)
                    };
                    Span<byte> bytes = stackalloc byte[HeaderBytes];
                    MemoryMarshal.Write(bytes, ref header);
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(bytes);
                        stream.Write(payload);
                    }
                    if (File.Exists(path)) File.Replace(temp, path, null, true);
                    else File.Move(temp, path);
                    writtenBytes = HeaderBytes + length;
                    return true;
                }
                catch (Exception e)
                {
                    WriteError = e.Message;
                    try { File.Delete(temp); } catch { }
                    return false;
                }
            }
        }

        public long CheckpointDiskSize(int chunkIndex)
        {
            string path = CheckpointPath(chunkIndex);
            try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
            catch { return 0; }
        }

        public void Delete()
        {
            try
            {
                if (Directory.Exists(DirectoryPath))
                    Directory.Delete(DirectoryPath, true);
            }
            catch { }
        }

        public static void DeleteAll()
        {
            try
            {
                if (Directory.Exists(RootDirectory))
                    Directory.Delete(RootDirectory, true);
            }
            catch { }
        }

        public static long TotalDiskBytes() => TotalDiskBytes(RootDirectory);

        public static long TotalDiskBytes(string root)
        {
            try
            {
                if (!Directory.Exists(root)) return 0;
                long total = 0;
                foreach (string file in Directory.EnumerateFiles(root, "*.bin", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                }
                return total;
            }
            catch { return 0; }
        }

        static int ReadExact(FileStream stream, Span<byte> buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int read = stream.Read(buffer.Slice(total));
                if (read <= 0) break;
                total += read;
            }
            return total;
        }

        // Content hash covering every input that can change Bullet's deterministic output.
        public static string ComputeHash(PmxAsset model, TimelineClip[] clips, double origin, double end,
            float trackWeight, bool ik, bool grants, bool morphs, Dictionary<int, Pose> externalParents,
            int rate, int frameBytes)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Append(hash, Magic);
            Append(hash, FormatVersion);
            Append(hash, MmdBullet.AbiVersion);
            Append(hash, rate);
            Append(hash, ChunkFrames);
            Append(hash, frameBytes);
            Append(hash, end - origin);
            Append(hash, trackWeight);
            Append(hash, (byte)((ik ? 1 : 0) | (grants ? 2 : 0) | (morphs ? 4 : 0)));

            var pmxHash = GetPmxHash(model);
            hash.AppendData(pmxHash);

            if (externalParents != null && externalParents.Count > 0)
            {
                var keys = new int[externalParents.Count];
                int idx = 0;
                foreach (int k in externalParents.Keys) keys[idx++] = k;
                Array.Sort(keys);
                Append(hash, keys.Length);
                foreach (int k in keys)
                {
                    Append(hash, k);
                    Append(hash, externalParents[k]);
                }
            }
            else Append(hash, 0);

            int activeCount = 0;
            for (int i = 0; i < clips.Length; i++)
            {
                var c = clips[i];
                if (c.asset is not MmdClip a || !a.motion || !a.motion.HasCharacterMotion ||
                    c.start > end || c.end < origin) continue;
                activeCount++;
                Append(hash, c.start - origin);
                Append(hash, c.end - origin);
                Append(hash, c.timeScale);
                Append(hash, c.clipIn);
                Append(hash, c.mixInDuration);
                Append(hash, c.mixOutDuration);
                if (c.mixInDuration > 0) AppendCurve(hash, c.mixInCurve);
                if (c.mixOutDuration > 0) AppendCurve(hash, c.mixOutCurve);
                hash.AppendData(GetVmdHash(a.motion));
            }
            Append(hash, activeCount);

            var digest = hash.GetHashAndReset();
            var sb = new StringBuilder(32);
            for (int i = 0; i < 16; i++) sb.Append(digest[i].ToString("x2"));
            return sb.ToString();
        }

        static byte[] GetPmxHash(PmxAsset model)
        {
            if (PmxHashes.TryGetValue(model.rigidBodies, out var cached) &&
                cached.bones == model.bones && cached.joints == model.joints &&
                cached.morphs == model.morphs && cached.boneNames == model.boneNames &&
                cached.morphNames == model.morphNames)
                return cached.digest;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Append(hash, model.bones.Length);
            for (int i = 0; i < model.bones.Length; i++)
            {
                ref var b = ref model.bones[i];
                Append(hash, b.position);
                Append(hash, b.fixedAxis);
                Append(hash, b.parent);
                Append(hash, b.layer);
                Append(hash, b.inheritParent);
                Append(hash, b.externalKey);
                Append(hash, b.target);
                Append(hash, b.iterations);
                Append(hash, b.flags);
                Append(hash, b.inheritWeight);
                Append(hash, b.angleLimit);
                if (b.links != null)
                {
                    Append(hash, b.links.Length);
                    for (int j = 0; j < b.links.Length; j++)
                    {
                        ref var l = ref b.links[j];
                        Append(hash, l.bone);
                        Append(hash, l.limited);
                        Append(hash, l.lower);
                        Append(hash, l.upper);
                    }
                }
                else Append(hash, 0);
                AppendString(hash, model.boneNames != null && i < model.boneNames.Length ? model.boneNames[i] : null);
            }

            Append(hash, model.rigidBodies.Length);
            for (int i = 0; i < model.rigidBodies.Length; i++)
            {
                ref var r = ref model.rigidBodies[i];
                Append(hash, r.bone);
                Append(hash, r.group);
                Append(hash, r.shape);
                Append(hash, r.mode);
                Append(hash, r.mask);
                Append(hash, r.size);
                Append(hash, r.position);
                Append(hash, r.rotation);
                Append(hash, r.mass);
                Append(hash, r.linearDamping);
                Append(hash, r.angularDamping);
                Append(hash, r.restitution);
                Append(hash, r.friction);
            }

            var joints = model.joints ?? Array.Empty<PmxAsset.Joint>();
            Append(hash, joints.Length);
            for (int i = 0; i < joints.Length; i++)
            {
                ref var j = ref joints[i];
                Append(hash, j.type);
                Append(hash, j.bodyA);
                Append(hash, j.bodyB);
                Append(hash, j.position);
                Append(hash, j.rotation);
                Append(hash, j.linearLower);
                Append(hash, j.linearUpper);
                Append(hash, j.angularLower);
                Append(hash, j.angularUpper);
                Append(hash, j.linearSpring);
                Append(hash, j.angularSpring);
            }

            var morphs = model.morphs ?? Array.Empty<PmxAsset.Morph>();
            Append(hash, morphs.Length);
            for (int i = 0; i < morphs.Length; i++)
            {
                ref var m = ref morphs[i];
                Append(hash, m.type);
                AppendString(hash, model.morphNames != null && i < model.morphNames.Length ? model.morphNames[i] : null);
                if (m.type is 0 or 2 or 9 or 10 && m.offsets != null)
                {
                    Append(hash, m.offsets.Length);
                    for (int j = 0; j < m.offsets.Length; j++)
                    {
                        ref var o = ref m.offsets[j];
                        Append(hash, o.index);
                        Append(hash, o.weight);
                        Append(hash, o.translation);
                        Append(hash, o.rotation);
                        Append(hash, o.velocity);
                        Append(hash, o.torque);
                        Append(hash, o.local);
                    }
                }
                else Append(hash, 0);
            }

            var digest = hash.GetHashAndReset();
            PmxHashes.AddOrUpdate(model.rigidBodies, new PmxHashEntry
            {
                bones = model.bones, joints = model.joints, morphs = model.morphs,
                boneNames = model.boneNames, morphNames = model.morphNames, digest = digest
            });
            return digest;
        }

        static byte[] GetVmdHash(VmdAsset v)
        {
            if (VmdHashes.TryGetValue(v.boneTracks, out var cached) &&
                cached.bones == v.bones && cached.morphs == v.morphs &&
                cached.visibility == v.visibility && cached.morphTracks == v.morphTracks &&
                cached.ikTracks == v.ikTracks)
                return cached.digest;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            Append(hash, v.boneTracks.Length);
            for (int i = 0; i < v.boneTracks.Length; i++)
            {
                var t = v.boneTracks[i];
                AppendString(hash, t.name);
                Append(hash, t.indices.Length);
                for (int j = 0; j < t.indices.Length; j++)
                {
                    ref var k = ref v.bones[t.indices[j]];
                    Append(hash, k.frame);
                    Append(hash, k.translation);
                    Append(hash, k.rotation);
                    Append(hash, k.x);
                    Append(hash, k.y);
                    Append(hash, k.z);
                    Append(hash, k.r);
                }
            }

            var morphTracks = v.morphTracks ?? Array.Empty<VmdAsset.Track>();
            Append(hash, morphTracks.Length);
            for (int i = 0; i < morphTracks.Length; i++)
            {
                var t = morphTracks[i];
                AppendString(hash, t.name);
                Append(hash, t.indices.Length);
                for (int j = 0; j < t.indices.Length; j++)
                {
                    ref var k = ref v.morphs[t.indices[j]];
                    Append(hash, k.frame);
                    Append(hash, k.weight);
                }
            }

            var ikTracks = v.ikTracks ?? Array.Empty<VmdAsset.Track>();
            Append(hash, ikTracks.Length);
            for (int i = 0; i < ikTracks.Length; i++)
            {
                var t = ikTracks[i];
                AppendString(hash, t.name);
                Append(hash, t.indices.Length);
                for (int j = 0; j < t.indices.Length; j++)
                {
                    ref var vis = ref v.visibility[t.indices[j]];
                    Append(hash, vis.frame);
                    Append(hash, vis.ik[t.switchIndices[j]].enabled);
                }
            }

            var digest = hash.GetHashAndReset();
            VmdHashes.AddOrUpdate(v.boneTracks, new VmdHashEntry
            {
                bones = v.bones, morphs = v.morphs, visibility = v.visibility,
                morphTracks = v.morphTracks, ikTracks = v.ikTracks, digest = digest
            });
            return digest;
        }

        static void AppendCurve(IncrementalHash hash, AnimationCurve curve)
        {
            if (curve == null) { Append(hash, 0); return; }
            var keys = curve.keys;
            Append(hash, keys.Length);
            for (int i = 0; i < keys.Length; i++)
            {
                var k = keys[i];
                Append(hash, k.time);
                Append(hash, k.value);
                Append(hash, k.inTangent);
                Append(hash, k.outTangent);
                Append(hash, k.inWeight);
                Append(hash, k.outWeight);
                Append(hash, (int)k.weightedMode);
            }
        }

        static void AppendString(IncrementalHash hash, string value)
        {
            if (string.IsNullOrEmpty(value)) { Append(hash, 0); return; }
            var bytes = Encoding.UTF8.GetBytes(value);
            Append(hash, bytes.Length);
            hash.AppendData(bytes);
        }

        static void Append<T>(IncrementalHash hash, T value) where T : unmanaged
        {
            Span<byte> buf = stackalloc byte[Unsafe.SizeOf<T>()];
            MemoryMarshal.Write(buf, ref value);
            hash.AppendData(buf);
        }
    }
}
