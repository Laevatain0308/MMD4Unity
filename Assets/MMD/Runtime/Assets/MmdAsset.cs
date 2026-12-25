using UnityEngine.Scripting.APIUpdating;
using UnityEngine;

namespace MMD.Runtime.Assets
{
    [MovedFrom("MMD")]
    public abstract class MmdAsset : ScriptableObject
    {
        [System.NonSerialized]  public byte[] source;
        public int parsedBytes, sourceBytes;
        [System.NonSerialized] public byte[] unknownTail;
        public string[] warnings;
    }
}
