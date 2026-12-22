using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerLook
    {
        public Vector3 Angles(float deltaX, float deltaY, float pitch, float dt)
        {
            return new Vector3(Mathf.Clamp(pitch - deltaY * .1f, -86f, 86f), deltaX * .1f, 0f);
        }
    }
}
