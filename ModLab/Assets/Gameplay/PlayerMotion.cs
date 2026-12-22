using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerMotion
    {
        public float vertical;

        public Vector3 Velocity(Vector3 move, Vector3 forward, Vector3 aim, Vector3 wallNormal,
            Vector3 aimPoint, Vector3 position, bool grounded, bool jump, bool sprint, float dt)
        {
            if (grounded) vertical = jump ? 7.4f : -2f;
            vertical -= 20f * dt;
            return move * (sprint ? 8f : 4.8f) + Vector3.up * vertical;
        }
    }
}
