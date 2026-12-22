using UnityEngine;
namespace ModLab
{
    [DisallowMultipleComponent]
    public sealed class LevelItem : MonoBehaviour
    {
        [Tooltip("Stable replacement ID. Keep unique across the level.")]
        public string key;
        [Tooltip("Optional stable prefab family. Every copy shares the same family.")]
        public string family;
    }
}
