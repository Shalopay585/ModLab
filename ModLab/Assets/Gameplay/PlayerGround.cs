using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerGround
    {
        public bool Check(bool touching, float vertical, Vector3 position)
        {
            return touching && vertical <= 0f;
        }
    }
}
