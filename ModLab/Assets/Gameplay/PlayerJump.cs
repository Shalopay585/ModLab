using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerJump
    {
        public float Takeoff(float vertical, bool grounded, bool jump, Vector3 move, Vector3 wallNormal, float dt)
        {
            if (grounded) return jump ? 7.4f : -2f;
            return vertical;
        }
    }
}
