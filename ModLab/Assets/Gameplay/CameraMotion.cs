using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class CameraMotion
    {
        public float Roll(Vector3 wallNormal, Vector3 right, Vector3 velocity, Vector3 move,
            bool grounded, bool sprint, float dt)
        {
            return 0f;
        }

        public float FieldOfView(Vector3 velocity, Vector3 move, bool grounded, bool sprint, float dt)
        {
            return 72f;
        }
    }
}
