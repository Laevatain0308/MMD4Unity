using UnityEngine.Scripting.APIUpdating;
using UnityEngine;

namespace MMD.Runtime.Assets
{
    [MovedFrom("MMD")]
    public abstract class MmdAsset : ScriptableObject
    {
        [HideInInspector] public byte[] source;
        public int parsedBytes;
        public byte[] unknownTail;
        public string[] warnings;
    }
}
