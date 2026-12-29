using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MMD.Runtime.Animation
{
    enum MmdPhysicsPriority { Live, Playhead, Bake, Precompute }

    // Coordinates parallel Bullet 2.75 native entry across characters.
    // Independent worlds run concurrently with no global native mutex: Live and
    // Playhead enter immediately, while Bake and Precompute share a bounded
    // multi-core pool so heavy background loads leave CPU headroom for the main thread.
    static class MmdPhysicsScheduler
    {
        static readonly object Gate = new();
        static readonly long[] next = new long[4], serving = new long[4];
        static readonly int BackgroundLimit = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        static int activeBackground, activeTotal, freezeCount, bakeBurst;
        const int MaxBakeBurst = 8;

        static bool CanEnter(int lane, long ticket)
        {
            if (freezeCount > 0) return false;
            if (lane < 2) return true;
            if (activeBackground >= BackgroundLimit || serving[lane] != ticket) return false;
            bool hasBake = next[2] != serving[2];
            bool hasPre = next[3] != serving[3];
            if (lane == 2) return !hasPre || bakeBurst < MaxBakeBurst;
            return !hasBake || bakeBurst >= MaxBakeBurst;
        }

        internal readonly struct Lease : IDisposable
        {
            readonly int lane;
            internal Lease(int lane) => this.lane = lane;
            public void Dispose()
            {
                lock (Gate)
                {
                    if (lane >= 2)
                    {
                        bakeBurst = lane == 3 ? 0 : Math.Min(MaxBakeBurst, bakeBurst + 1);
                        activeBackground--;
                    }
                    activeTotal--;
                    Monitor.PulseAll(Gate);
                }
            }
        }

        // Deterministic barrier for tests that need to hold native lanes without racing.
        internal readonly struct FreezeLease : IDisposable
        {
            public void Dispose()
            {
                lock (Gate)
                {
                    freezeCount--;
                    Monitor.PulseAll(Gate);
                }
            }
        }

        internal static FreezeLease Freeze()
        {
            lock (Gate)
            {
                freezeCount++;
                while (activeTotal > 0) Monitor.Wait(Gate);
                return default;
            }
        }

        public static Lease Enter(MmdPhysicsPriority priority)
        {
            int lane = (int)priority;
            lock (Gate)
            {
                long ticket = next[lane]++;
                while (!CanEnter(lane, ticket))
                    Monitor.Wait(Gate);
                serving[lane]++;
                if (lane >= 2) activeBackground++;
                activeTotal++;
                if (lane >= 2 && activeBackground < BackgroundLimit) Monitor.PulseAll(Gate);
                return new Lease(lane);
            }
        }

        // One background producer per content hash. Peers wake on a commit or
        // ownership release; their interactive requests always remain independent.
        sealed class Producer
        {
            internal MmdPhysicsSession owner;
            internal TaskCompletionSource<bool> change;
        }

        static readonly Dictionary<string, Producer> producers = new();

        internal static Task Claim(string path, MmdPhysicsSession session)
        {
            lock (producers)
            {
                if (!producers.TryGetValue(path, out var entry))
                {
                    producers.Add(path, new Producer { owner = session });
                    return null;
                }
                if (entry.owner == session) return null;
                entry.change ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                return entry.change.Task;
            }
        }

        internal static void Notify(string path, MmdPhysicsSession session, bool release)
        {
            lock (producers)
            {
                if (!producers.TryGetValue(path, out var entry) || entry.owner != session) return;
                if (release) producers.Remove(path);
                entry.change?.TrySetResult(true);
                entry.change = null;
            }
        }

        // Only successors reading the same disk history need to wait for its tail.
        static readonly Dictionary<Task, string> pending = new();

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        static void RegisterReloadBarrier()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += () => Barrier().GetAwaiter().GetResult();
        }
#endif
        public static void Track(Task task, string path = null)
        {
            lock (pending) pending.Add(task, path);
            task.ContinueWith(done =>
            {
                lock (pending) pending.Remove(done);
                if (done.IsFaulted) UnityEngine.Debug.LogException(done.Exception);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        public static Task Barrier(string path = null, string source = null)
        {
            lock (pending)
            {
                if (pending.Count == 0) return Task.CompletedTask;
                var dependencies = new List<Task>();
                foreach (var item in pending)
                    if (path == null || item.Value == path || (source != null && source == item.Value))
                        dependencies.Add(item.Key);
                return Task.WhenAll(dependencies);
            }
        }
    }
}
