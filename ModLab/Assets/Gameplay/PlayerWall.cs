using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerWall
    {
        public Vector3 Normal(Vector3 hitNormal, Vector3 position, Vector3 forward, Vector3 right)
        {
            return hitNormal;
        }
    }
}
