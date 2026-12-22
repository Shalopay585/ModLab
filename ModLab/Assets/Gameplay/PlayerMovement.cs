using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerMovement
    {
        public Vector3 Velocity(Vector3 move, float speed, float vertical, Vector3 forward, Vector3 aim,
            Vector3 wallNormal, Vector3 aimPoint, Vector3 position, bool grounded, bool jump, bool sprint, float dt)
        {
            return move * speed + Vector3.up * vertical;
        }
    }
}
