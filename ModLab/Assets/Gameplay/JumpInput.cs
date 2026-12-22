using UnityEngine;

namespace ModLab.Gameplay
{
    public sealed class JumpInput
    {
        public bool Pressed(bool pressed, bool held, bool grounded, float dt)
        {
            return pressed;
        }
    }
}
