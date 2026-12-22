using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerImpulse
    {
        public Vector3 Apply(Vector3 velocity, Vector3 impulse, Vector3 position, bool grounded, float dt)
        {
            return Vector3.ClampMagnitude(velocity, 65f) + impulse;
        }
    }
}
