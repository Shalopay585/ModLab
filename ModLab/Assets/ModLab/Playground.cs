using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModLab
{
    public static class Playground
    {
        public static System.Collections.Generic.List<Rigidbody> Create(Scene level)
        {
            foreach (var existing in level.GetRootGameObjects())
                if (existing.name=="Outdoor test range")
                    return new System.Collections.Generic.List<Rigidbody>(existing.GetComponentsInChildren<Rigidbody>());
            var props = new System.Collections.Generic.List<Rigidbody>();
            var root = new GameObject("Outdoor test range");
            SceneManager.MoveGameObjectToScene(root, level);
            var surface = Resources.Load<Material>("LabSurface");
            var colors = new System.Collections.Generic.Dictionary<string, Material>();
            GameObject Place(string name, PrimitiveType shape, Vector3 pos, Vector3 size, string color, bool physical=false)
            {
                var item = GameObject.CreatePrimitive(shape);
                item.name = name;
                item.transform.SetParent(root.transform);
                item.transform.position = pos;
                item.transform.localScale = size;
                if (!colors.TryGetValue(color, out var mat))
                {
                    ColorUtility.TryParseHtmlString("#"+color, out var tint);
                    mat = new Material(surface) { color=tint };
                    mat.SetFloat("_Smoothness", .17f);
                    colors[color] = mat;
                }
                item.GetComponent<Renderer>().sharedMaterial = mat;
                if (physical) props.Add(item.AddComponent<Rigidbody>());
                return item;
            }
            void Box(string name, float x,float y,float z,float w,float h,float d,string tint) =>
                Place(name,PrimitiveType.Cube,new Vector3(x,y,z),new Vector3(w,h,d),tint);

            Box("Meadow",0,-.63f,0,160,1,160,"799D65");
            Box("Deck",0,-.1f,1,16,.2f,24,"B1B8B0");
            for(int j=0;j<11;j++) {
                Box("Distance stripe",-4,.003f,-9+j*2,.6f,.005f,.07f,"FCF7DD");
                Box("Distance stripe",4,.003f,-9+j*2,.6f,.005f,.07f,"FCF7DD");
            }
            for(int j=0;j<4;j++) {
                float height = .35f + j*.36f;
                Box("Step",-5.8f,height/2,1+1.6f*j,3,height,1.55f,"536D7C");
                Box("Edge",-5.8f,height, .25f+1.6f*j,3,.035f,.08f,"FFBD57");
            }
            Box("Practice wall",7.6f,2.25f,0,.38f,4.5f,16,"365465");
            for(int i=0;i<3;i++)
                Box("Wall stripe",7.4f,1+i*1.3f,0,.025f,.06f,16,"4FE4CB");
            for(int x=-1;x<=1;x+=2) {
                Box("Gate",x*2.75f,2,10,.38f,4,.45f,"204956");
                Box("Gate marking",x*2.75f,2.85f,10,.4f,.3f,.48f,"4FE4CB");
            }
            Box("Gate",0,4,10,5.88f,.32f,.45f,"204956");
            for(int n=0;n<6;n++)
                Place("Movable crate", PrimitiveType.Cube, new Vector3(2.4f+n%3*1.08f,.53f+(n/3)*1.08f,3),Vector3.one,"DE794A",true);
            Place("Ball",PrimitiveType.Sphere,new Vector3(-2,.64f,.5f),Vector3.one*1.22f,"258F98",true);
            for(int i=0;i<30;i++) {
                float a=i*2.39996f, radius=18+(i*17%29);
                Vector3 p = new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*radius;
                Place("Trunk",PrimitiveType.Cylinder,p+Vector3.up,new Vector3(.55f,1.25f,.55f),"775742");
                Place("Crown",PrimitiveType.Sphere,p+Vector3.up*3,new Vector3(3,4+i%3,3),i%2==0?"356858":"4A8060");
                if (i%2==0) Place("Hill",PrimitiveType.Sphere,p.normalized*68-Vector3.up*4,new Vector3(48,20+i%7,46),"799D65");
            }
            RenderSettings.fog = true;
            RenderSettings.fogColor = new Color(.76f,.86f,.91f);
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity=.014f;
            return props;
        }
    }
}
