using UnityEngine;

namespace ModLab
{
    // Only dispatch contacts from the standard controller's Move, never teleports
    // or a mod-owned HandlesPlayer loop.
    internal sealed class PlayerContact : MonoBehaviour
    {
        readonly Gameplay.PlayerPush push = new Gameplay.PlayerPush();
        internal bool moving;
        internal Vector3 velocity;

        void OnControllerColliderHit(ControllerColliderHit hit)
        {
            var target = hit.rigidbody;
            if (!moving || !target || target.isKinematic) return;
            var impulse = push.Impulse(velocity, hit.normal, target.linearVelocity, target.mass, Time.deltaTime);
            if (impulse.sqrMagnitude > 0f)
                target.AddForceAtPosition(Vector3.ClampMagnitude(impulse, 100f), hit.point, ForceMode.Impulse);
        }
    }
}
