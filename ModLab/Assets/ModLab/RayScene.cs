#if MODLAB_DIRECT && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModLab
{
    // Preorder, stackless BVH. A rejected box jumps over the complete subtree.
    // Texture is data only, never a handle supplied by a script.
    internal sealed class RayScene
    {
        const int Width=1024;
        readonly GameMod owner;
        internal int revision;
        internal bool dirty=true;
        struct Face {
            internal Vector3 a,b,c,center;
            internal Vector4 tint;
        }
        readonly List<Face> faces=new List<Face>();
        Vector4[] nodes;
        internal Vector4[] Nodes=>nodes;
        int cursor;
        internal int Count {get; private set;}
        internal readonly Texture2D Data;
        internal RayScene(GameMod script) {
            owner=script;
            Data=owner.Own(new Texture2D(Width,1,TextureFormat.RGBAFloat,false,true));
            Data.Apply(false,false);
        }
        internal void Build(Scene level) {
            faces.Clear();cursor=0;
            int limit=Math.Min(SystemInfo.maxTextureSize*Width/6,(int)(Math.Max(1024L,SystemInfo.graphicsMemorySize)*1024*1024/1024));
            foreach(var root in level.GetRootGameObjects()) {
                if(!root.activeInHierarchy) continue;
                foreach(var filter in root.GetComponentsInChildren<MeshFilter>()) {
                    var mesh=filter.sharedMesh;
                    if(!mesh || !mesh.isReadable || mesh.vertexCount>limit*3 ||
                       !filter.TryGetComponent<MeshRenderer>(out var renderer) || !renderer.enabled) continue;
                    var materials=renderer.sharedMaterials;
                    var matrix=filter.transform.localToWorldMatrix;
                    var points=mesh.vertices;
                    for(int i=0;i<points.Length;i++) points[i]=matrix.MultiplyPoint3x4(points[i]);
                    for(int s=0;s<mesh.subMeshCount;s++) {
                        var mat=materials.Length==0?null:materials[Math.Min(s,materials.Length-1)];
                        if(!mat || mat.renderQueue>=3000 || mat.GetTag("ModLabDynamic",false,"")=="1") continue;
                        var tint=mat.HasProperty("_BaseColor")?mat.GetColor("_BaseColor"):Color.gray;
                        if(QualitySettings.activeColorSpace==ColorSpace.Linear) tint=tint.linear;
                        if(mat.HasProperty("_EmissionColor") && mat.IsKeywordEnabled("_EMISSION")) tint+=mat.GetColor("_EmissionColor");
                        if(mesh.GetTopology(s)!=MeshTopology.Triangles || mesh.GetIndexCount(s)>limit*3) continue;
                        var indices=mesh.GetTriangles(s);
                        if(indices.Length/3+faces.Count>limit) continue;
                        for(int k=0;k<indices.Length;k+=3) {
                            var a=points[indices[k]];var b=points[indices[k+1]];var c=points[indices[k+2]];
                            faces.Add(new Face {a=a,b=b,c=c,center=(a+b+c)/3,tint=tint});
                        }
                    }
                }
            }
            int height=Math.Max(1,(faces.Count*6+Width-1)/Width);
            if(height!=Data.height) {
                owner.ReserveGraphics(16L*Width*(height-Data.height));
                if(!Data.Reinitialize(Width,height)) throw new InvalidOperationException("Could not resize ray index.");
            }
            if(nodes==null || nodes.Length!=Width*height) nodes=new Vector4[Width*height];
            if(faces.Count>0) Node(0,faces.Count);
            Count=cursor;
            Data.SetPixelData(nodes,0);Data.Apply(false,false);
            faces.Clear();revision++;dirty=false;
        }
        void Node(int start,int n) {
            var box=new Bounds(faces[start].a,Vector3.zero);
            for(int i=start;i<start+n;i++) {
                var f=faces[i];box.Encapsulate(f.a);box.Encapsulate(f.b);box.Encapsulate(f.c);
            }
            int header=cursor;cursor+=2;
            if(n<=4) {
                for(int i=start;i<start+n;i++) {
                    var f=faces[i];
                    nodes[cursor++]=f.a;nodes[cursor++]=f.b-f.a;
                    nodes[cursor++]=f.c-f.a;nodes[cursor++]=f.tint;
                }
            } else {
                int axis=box.size.x>box.size.y?0:1;
                if(box.size.z>box.size[axis]) axis=2;
                faces.Sort(start,n,Comparer<Face>.Create((a,b)=>a.center[axis].CompareTo(b.center[axis])));
                Node(start,n/2);Node(start+n/2,n-n/2);
            }
            Vector3 lo=box.min-Vector3.one*.0005f,hi=box.max+Vector3.one*.0005f;
            nodes[header]=new Vector4(lo.x,lo.y,lo.z,cursor);
            nodes[header+1]=new Vector4(hi.x,hi.y,hi.z,n<=4?n:0);
        }
    }
}
#endif
