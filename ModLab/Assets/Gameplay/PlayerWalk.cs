using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerWalk
    {
        public float Speed(Vector3 move, bool grounded, float dt)
        {
            return 4.8f;
        }
    }
}
