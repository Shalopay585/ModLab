namespace ModLab
{
    internal static class GroundJump
    {
        public const string Id = "movement.jump";

        // Returns takeoff speed in tenths of a metre per second. Zero means no impulse.
        public static int Step(bool grounded, bool pressed, ref int state)
        {
            state = 0;
            if (grounded && pressed) return 74;
            return 0;
        }
    }
}
