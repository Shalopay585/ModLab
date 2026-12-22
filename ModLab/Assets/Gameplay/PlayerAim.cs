using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class PlayerAim
    {
        public Vector3 Target(Vector3 origin, Vector3 aim, bool hit, Vector3 hitPoint)
        {
            return hit ? hitPoint : origin + aim * 60f;
        }
    }
}
