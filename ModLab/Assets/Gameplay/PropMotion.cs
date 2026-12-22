using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PropMotion
    {
        public Vector3 Acceleration(Vector3 position, Vector3 velocity, Vector3 playerPosition,
            Vector3 playerForward, bool isCrate, float dt)
        {
            return -velocity * 0.08f;
        }
    }
}
