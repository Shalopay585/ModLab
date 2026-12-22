using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class SprintInput
    {
        public bool Active(bool shift, Vector3 move, bool grounded, float dt)
        {
            return shift;
        }
    }
}
