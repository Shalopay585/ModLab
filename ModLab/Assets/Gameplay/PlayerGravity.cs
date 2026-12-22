using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerGravity
    {
        public float Integrate(float vertical, bool grounded, Vector3 wallNormal, float dt)
        {
            return vertical - 20f * dt;
        }
    }
}
