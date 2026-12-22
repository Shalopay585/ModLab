using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class WalkInput
    {
        public Vector3 Direction(float horizontal, float forwardAxis, Vector3 right, Vector3 forward)
        {
            return Vector3.ClampMagnitude(right * horizontal + forward * forwardAxis, 1f);
        }
    }
}
