using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerCollision
    {
        public float Vertical(float vertical, bool ceiling, bool sides, bool floor, float dt)
        {
            return ceiling ? Mathf.Min(vertical, 0f) : vertical;
        }
    }
}
