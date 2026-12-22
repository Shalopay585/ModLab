using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerFov
    {
        public float Degrees(Vector3 velocity, Vector3 move, bool grounded, bool sprint, float dt)
        {
            return 72f;
        }
    }
}
