using UnityEngine;

namespace ModLab
{
    internal sealed class Impact : MonoBehaviour
    {
        float until=-1;
        Vector3 normal;
        public bool Recent=>Time.time<=until;
        public Vector3 Normal=>Recent?normal:Vector3.zero;
        void OnCollisionEnter(Collision hit) {Record(hit);}
        void OnCollisionStay(Collision hit) {Record(hit);}
        void Record(Collision hit) {
            if(hit.contactCount==0) return;
            normal=hit.GetContact(0).normal;
            until=Time.time+.08f;
        }
    }
}
