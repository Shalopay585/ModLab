using System;
using UnityEngine;

namespace ModLab
{
    internal sealed class TrustedTraversal : IDisposable
    {
        public delegate Vector3 Hook(Transform eye,Vector3 velocity,Vector3 move,Vector3 wall,bool grounded,bool sprint,float dt);
        GameObject root;
        public Hook Motion {get;private set;}
#if MODLAB_LIVE && !UNITY_EDITOR
        static Type ride;
#endif
        public TrustedTraversal(Transform parent)
        {
#if MODLAB_LIVE && !UNITY_EDITOR
            // Never take an assembly, type name or path from a mod.
            if(ride==null) {
                var bytes=Resources.Load<TextAsset>("Traversal").bytes;
                using var sha=System.Security.Cryptography.SHA256.Create();
                if(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","")!=FixturePin.Digest)
                    throw new InvalidOperationException("Bundled fixture changed.");
                ride=System.Reflection.Assembly.Load(bytes).GetType("Traversal.WallRide",true);
            }
            root=new GameObject("Traversal fixture");
            try {
                root.transform.SetParent(parent,false);
                var behaviour=root.AddComponent(ride);
                ride.GetMethod("Bind").Invoke(behaviour,new object[]{Resources.Load<Material>("LabSurface")});
                Motion=(Hook)Delegate.CreateDelegate(typeof(Hook),behaviour,ride.GetMethod("Motion"));
            } catch {Dispose();throw;}
#else
            throw new InvalidOperationException("Only available in the supervised build.");
#endif
        }
        public void Dispose()
        {
            Motion=null;
            if(root) {root.SetActive(false); UnityEngine.Object.Destroy(root);}
        }
    }
}
