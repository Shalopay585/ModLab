using UnityEngine;

// Compiled separately, excluded from the game assemblies. No Update, coroutine or
// static event registration. Every frame is driven by the session's movement hook.
namespace Traversal
{
    public sealed class WallRide : MonoBehaviour
    {
        float roll,remaining;
        Transform ribbon;
        Material paint;

        public void Bind(Material surface)
        {
            var marker=GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.name="Slipstream";
            marker.GetComponent<Collider>().enabled=false;
            ribbon=marker.transform;
            ribbon.SetParent(transform,false);
            ribbon.localScale=new Vector3(.075f,.035f,2.6f);
            paint=new Material(surface) {color=new Color(.15f,1f,.79f)};
            marker.GetComponent<Renderer>().sharedMaterial=paint;
            marker.SetActive(false);
        }

        public Vector3 Motion(Transform eye,Vector3 velocity,Vector3 move,Vector3 wall,bool grounded,bool sprint,float dt)
        {
            if(grounded) remaining=2.8f;
            bool running=!grounded && sprint && remaining>0 && wall.sqrMagnitude>.8f &&
                Mathf.Abs(wall.y)<.22f && move.sqrMagnitude>.1f;
            float side=Mathf.Sign(Vector3.Dot(wall,eye.parent.right));
            roll=Mathf.Lerp(roll,running?side*16:0,1-Mathf.Exp(-12*dt));
            eye.localRotation*=Quaternion.AngleAxis(roll,Vector3.forward);
            ribbon.gameObject.SetActive(running);
            if(!running) return velocity;
            remaining-=dt;
            var along=Vector3.ProjectOnPlane(move,wall).normalized;
            ribbon.position=eye.position+along*1.65f-wall*.46f-Vector3.up*.53f;
            if(along.sqrMagnitude>.01f) ribbon.rotation=Quaternion.LookRotation(along);
            return along*11f-wall*1.3f+Vector3.up*Mathf.Max(-.55f,velocity.y);
        }
        void OnDestroy() {if(paint) Destroy(paint);}
    }
}
