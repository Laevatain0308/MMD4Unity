using UnityEngine;
using UnityEngine.Playables;

namespace MMD.Runtime.Animation
{
    abstract class MmdMixer<T> : PlayableBehaviour where T : Component
    {
        protected abstract void Evaluate(T target, Playable playable, FrameData info);
        protected abstract void Release(T target);

        T target;
        PlayableDirector director;
        public override void OnPlayableCreate(Playable playable)
        {
            director = playable.GetGraph().GetResolver() as PlayableDirector;
            if (director)
                director.stopped += Stopped;
        }
        internal double Time(Playable p) => director ? director.time : p.GetTime();
        void Stopped(PlayableDirector sender) => Release();
        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            var next = playerData as T;
            if (target != next)
                Release();
            target = next;
            if (target)
                Evaluate(target, playable, info);
        }
        void Release()
        {
            if (target)
                Release(target);
            target = null;
        }
        public override void OnPlayableDestroy(Playable playable)
        {
            if (director)
                director.stopped -= Stopped;
            Release();
        }
    }
}
