using UnityEngine;

namespace SceneReplay.Unity
{
    /// <summary>Passive provenance for a generated rigid scene assembly. Never runs external tools.</summary>
    [DisallowMultipleComponent, AddComponentMenu("")]
    public sealed class GeneratedModelBinding : MonoBehaviour
    {
        [HideInInspector] public string revision;
        [HideInInspector] public MeshFilter[] parts;
    }
}
