using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerSprint
    {
        public float Speed(float walkSpeed, bool sprint, Vector3 move, bool grounded, float dt)
        {
            return sprint ? 8f : walkSpeed;
        }
    }
}
