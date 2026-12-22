using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace ModLab
{
    // All mesh and texture resources belong to one live revision.
    internal sealed class ModelFactory : IDisposable
    {
        readonly List<Object> owned=new List<Object>();
        readonly List<Action> effects=new List<Action>();
        readonly Dictionary<string,Material> materials=new Dictionary<string,Material>();
        readonly Transform eye;
        ModApi api;
        public void Bind(ModApi memory)=>api=memory;
        public ModelFactory(Transform view,ModApi memory) {eye=view;api=memory;}
        T Own<T>(T value) where T:Object {owned.Add(value);return value;}
        static Vector3 V(float[] a)=>new Vector3(a[0],a[1],a[2]);
        internal static Color Tint(string hex) {ColorUtility.TryParseHtmlString("#"+hex,out var color);return color;}

        Material Surface(Element e)
        {
            string key=e.color+e.accent+e.pattern+e.metallic+"/"+e.gloss;
            if(materials.TryGetValue(key,out var old)) return old;
            var mat=Own(new Material(Resources.Load<Material>("LabSurface")));
            materials.Add(key,mat);
            mat.SetFloat("_Metallic",e.metallic);
            mat.SetFloat("_Smoothness",e.gloss);
            var a=Tint(e.color); var b=Tint(e.accent);
            mat.color=a;
            if(e.pattern=="glow") {
                mat.EnableKeyword("_EMISSION"); mat.SetColor("_EmissionColor",a*2);
            } else if(e.pattern!="flat") {
                const int n=96;
                var tex=Own(new Texture2D(n,n,TextureFormat.RGBA32,true));
                var pixels=new Color32[n*n];
                for(int i=0;i<pixels.Length;i++) {
                    float u=i%n/(float)n, v=i/n/(float)n;
                    float noise=Mathf.PerlinNoise(u*10,v*10);
                    float mix=e.pattern switch {
                        "stripes"=>Mathf.Repeat(v*8,1)<.22f?1:0,
                        "checks"=>((i%n/12+i/n/12)%2),
                        "dots"=>Vector2.Distance(new Vector2(Mathf.Repeat(8*u,1),Mathf.Repeat(8*v,1)),Vector2.one*.5f)<.24f?1:0,
                        "grain"=>Mathf.PerlinNoise(u*40,v*4),
                        "scales"=>Mathf.Repeat(v*9+Mathf.Sin(u*37.7f)*.24f,1)<.18f?1:noise*.35f,
                        _=>Mathf.Pow(Mathf.Abs(Mathf.Sin((u+v)*14+noise*4)),5)
                    };
                    pixels[i]=Color.Lerp(a,b,mix);
                }
                tex.SetPixels32(pixels); tex.Apply(true,true);
                mat.color=Color.white; mat.SetTexture("_BaseMap",tex);
            }
            return mat;
        }

        Mesh Geometry(Element part)
        {
            var mesh=Own(new Mesh {name=part.label});
            var points=new List<Vector3>(); var uv=new List<Vector2>(); var indices=new List<int>();
            if(part.shape=="mesh") {
                for(int i=0;i<part.vertices.Length;i+=3) {
                    var p=new Vector3(part.vertices[i],part.vertices[i+1],part.vertices[i+2]);
                    points.Add(p); uv.Add(new Vector2(p.x+.5f,p.y+p.z+.5f));
                }
                indices.AddRange(part.triangles);
            } else {
                const int segments=32;
                var profile=part.vertices;
                if(part.shape=="cone") profile=new[]{0f,-.5f,.5f,-.5f,0f,.5f};
                if(part.shape=="ring") {
                    profile=new float[26];
                    for(int i=0;i<=12;i++) {
                        float a=i*Mathf.PI/6;
                        profile[i*2]=.4f+.1f*Mathf.Cos(a); profile[i*2+1]=.1f*Mathf.Sin(a);
                    }
                }
                for(int j=0;j<profile.Length/2;j++) for(int i=0;i<=segments;i++) {
                    float u=i/(float)segments,t=u*Mathf.PI*2;
                    int k=points.Count;
                    points.Add(new Vector3(Mathf.Cos(t)*profile[2*j],profile[2*j+1],Mathf.Sin(t)*profile[2*j]));
                    uv.Add(new Vector2(u,j/(profile.Length/2f-1)));
                    if(j>0 && i>0) {
                        int a=k-segments-2;
                        indices.AddRange(new[]{a,k-1,k,a,k,a+1});
                    }
                }
            }
            mesh.SetVertices(points); mesh.SetUVs(0,uv); mesh.SetTriangles(indices,0);
            mesh.RecalculateNormals(); mesh.RecalculateBounds(); return mesh;
        }

        public void Build(Scene scene,Transform root,Design design,Dictionary<string,LevelItem> level)
        {
            var nodes=new Transform[design.parts.Length];
            for(int i=0;i<nodes.Length;i++) {
                var part=design.parts[i];
                if(part.shape=="spell") continue;
                if(part.target.StartsWith("prefab:",StringComparison.Ordinal)) {
                    var copies=level.Values.Where(o=>o.family==part.target).ToArray();
                    if(copies.Length==0) throw new InvalidOperationException("Unknown prefab");
                    Mesh replacement=null;
                    if(part.shape!="paint" && part.shape!="remove") {
                        if(part.shape=="mesh" || part.shape=="lathe" || part.shape=="cone" || part.shape=="ring") replacement=Geometry(part);
                        else {
                            var temp=GameObject.CreatePrimitive(part.shape=="ball"?PrimitiveType.Sphere:part.shape=="capsule"?PrimitiveType.Capsule:part.shape=="cylinder"?PrimitiveType.Cylinder:PrimitiveType.Cube);
                            replacement=temp.GetComponent<MeshFilter>().sharedMesh;
                            temp.SetActive(false);Object.Destroy(temp);
                        }
                    }
                    foreach(var copy in copies) {
                        if(part.shape=="remove") {copy.gameObject.SetActive(false);continue;}
                        copy.GetComponent<Renderer>().sharedMaterial=Surface(part);
                        if(!replacement) continue;
                        copy.GetComponent<MeshFilter>().sharedMesh=replacement;
                        var scale=V(part.size);
                        if(part.shape=="cylinder" || part.shape=="capsule") scale.y*=.5f;
                        copy.transform.localScale=scale;
                        if(copy.TryGetComponent<BoxCollider>(out var box)) {
                            box.center=replacement.bounds.center;box.size=replacement.bounds.size;
                        }
                    }
                    continue;
                }
                if(part.target.StartsWith("material:",StringComparison.Ordinal)) {
                    var targets=level.Values.Select(o=>o.GetComponent<Renderer>()).Where(r=>r && r.sharedMaterial && r.sharedMaterial.name==part.target.Substring(9)).ToArray();
                    if(targets.Length==0) throw new InvalidOperationException("Unknown material");
                    foreach(var r in targets) r.sharedMaterial=Surface(part);
                    continue;
                }
                if(part.target!="new") {
                    var original=level[part.target].gameObject;
                    if(part.shape=="paint") {original.GetComponent<Renderer>().sharedMaterial=Surface(part);continue;}
                    original.SetActive(false);
                    if(part.shape=="remove") continue;
                }
                GameObject item;
                if(part.shape=="mesh" || part.shape=="lathe" || part.shape=="cone" || part.shape=="ring") {
                    item=new GameObject(part.label);
                    SceneManager.MoveGameObjectToScene(item,scene);
                    item.transform.SetParent(root,false);
                    item.AddComponent<MeshFilter>().sharedMesh=Geometry(part);
                    item.AddComponent<MeshRenderer>();
                    if(part.solid) item.AddComponent<MeshCollider>().sharedMesh=item.GetComponent<MeshFilter>().sharedMesh;
                } else {
                    var type=part.shape=="box"?PrimitiveType.Cube:part.shape=="ball"?PrimitiveType.Sphere:
                        part.shape=="capsule"?PrimitiveType.Capsule:PrimitiveType.Cylinder;
                    item=GameObject.CreatePrimitive(type); item.name=part.label;
                    SceneManager.MoveGameObjectToScene(item,scene);
                    // Unity's default cylinder uses a capsule. On a wide platform its
                    // radius pushes the collision surface far above the visible deck.
                    if(!part.solid || type==PrimitiveType.Cylinder) item.GetComponent<Collider>().enabled=false;
                    if(part.solid && type==PrimitiveType.Cylinder)
                        item.AddComponent<MeshCollider>().sharedMesh=item.GetComponent<MeshFilter>().sharedMesh;
                }
                var t=nodes[i]=item.transform;
                t.SetParent(part.parent<0?root:nodes[part.parent],false);
                t.localPosition=V(part.position); t.localEulerAngles=V(part.rotation);
                var size=V(part.size);
                if(part.shape=="capsule" || part.shape=="cylinder") size.y*=.5f;
                t.localScale=size;
                item.GetComponent<Renderer>().sharedMaterial=Surface(part);
                if(t.lossyScale.magnitude>400 || t.position.magnitude>500) throw new InvalidOperationException("Model too large.");
                Animate(item,part);
            }
        }

        void Animate(GameObject go,Element e)
        {
            var t=go.transform; var origin=t.localPosition;
            float start=Time.time;
            if(e.action=="spin") effects.Add(()=>t.Rotate(Vector3.up,e.speed*Time.deltaTime));
            if(e.action=="orbit") effects.Add(()=>t.localPosition=Quaternion.Euler(0,(Time.time-start)*e.speed,0)*origin);
            if(e.action=="float") effects.Add(()=>t.localPosition=origin+Vector3.up*(e.radius*Mathf.Sin((Time.time-start)*e.speed)));
            if(e.action=="vector") {
                var slot=new[]{new Number(e.slot)};
                effects.Add(()=>{
                    var v=api.Invoke(Effect.Vector,slot);
                    t.localPosition=origin+Vector3.ClampMagnitude(new Vector3(v.x,v.y,v.z),150);
                });
            }
            if(e.action=="collect" || e.action=="pulse" || e.pattern=="glow") {
                var light=go.AddComponent<Light>(); light.type=LightType.Point;
                light.color=Tint(e.color); light.range=Mathf.Clamp(e.radius,2,12);
                float power=Mathf.Clamp(e.strength,1,12); light.intensity=power;
                if(e.action=="collect") {
                    light.enabled=false;
                    effects.Add(()=>{if((eye.position-t.position).sqrMagnitude<9) light.enabled=true;});
                }
                if(e.action=="pulse") effects.Add(()=>light.intensity=power*(.55f+.45f*Mathf.Sin((Time.time-start)*e.speed)));
            }
            if(e.action=="burst") {
                var particles=go.AddComponent<ParticleSystem>();
                particles.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
                var main=particles.main; main.maxParticles=64;main.startColor=Tint(e.accent);
                main.startLifetime=.65f; main.startSpeed=Mathf.Clamp(e.strength,1,12); main.startSize=.09f;
                var shape=particles.shape; shape.shapeType=ParticleSystemShapeType.Sphere; shape.radius=.1f;
                var emission=particles.emission; emission.rateOverTime=0;
                emission.SetBursts(new[]{new ParticleSystem.Burst(0,32,100,1.5f)});
                particles.GetComponent<ParticleSystemRenderer>().sharedMaterial=Surface(e);
                particles.Play();
            }
        }
        public void Tick() {foreach(var update in effects) update();}
        public void Dispose() {foreach(var item in owned) if(item) Object.Destroy(item); owned.Clear();effects.Clear();}
    }
}
