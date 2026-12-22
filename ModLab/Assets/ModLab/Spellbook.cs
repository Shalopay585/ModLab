using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Object=UnityEngine.Object;

namespace ModLab
{
    internal sealed class Spellbook : IDisposable
    {
        readonly Dictionary<int,Element> spells=new Dictionary<int,Element>();
        readonly List<Action> shots=new List<Action>();
        readonly GameObject root;
        readonly List<Material> materials=new List<Material>();
        readonly Transform eye;
        float ready;
#if MODLAB_DIRECT && !UNITY_EDITOR
        readonly SortedDictionary<int,SpellExtension> extra=new SortedDictionary<int,SpellExtension>();
        internal string SelectedKey=>extra.TryGetValue(Selection,out var entry)?entry.key:null;
        internal string Display=>Selection+"    "+(extra.TryGetValue(Selection,out var entry)?entry.name:spells[Selection].label)+(extra.Count>0?"     /     Tab to cycle":"     /     1 – 3   Select");
        internal void Bind(List<SpellExtension> additions,string key) {
            if(additions==null) return;
            int slot=4;
            foreach(var item in additions) {
                while(spells.ContainsKey(slot)) slot++;
                extra.Add(slot,item);
                if(item.key==key) Selection=slot;
                slot++;
            }
        }
#else
        internal string Display=>Selection+"    "+spells[Selection].label+"     /     1 – 3   Select";
#endif
        public int Selection {get;private set;}
        static Element Default(string label,string effect,string color,float strength)=>
            new Element {label=label,shape="spell",action=effect,color=color,speed=25,strength=strength,radius=5};

        public Spellbook(Transform view,IEnumerable<Element> additions,int selected)
        {
            eye=view;
            spells[1]=Default("Fireball","fire","FF681C",12);
            spells[2]=Default("Ice projectile","ice","52DEFF",3);
            spells[3]=Default("Telekinesis","pull","B477FF",9);
            foreach(var e in additions.Where(e=>e.shape=="spell")) spells[e.target[6]-'0']=e;
            Selection=spells.ContainsKey(selected)?selected:1;
            root=new GameObject("Active magic");
            root.transform.SetParent(eye.parent.parent,false);
        }

        public void Tick()
        {
            var keyboard=Keyboard.current;
            if(keyboard!=null) foreach(var pair in spells)
                if(keyboard[(Key)((int)Key.Digit1+pair.Key-1)].wasPressedThisFrame) Selection=pair.Key;
#if MODLAB_DIRECT && !UNITY_EDITOR
            if(keyboard!=null && extra.Count>0) {
                foreach(var pair in extra)
                    if(pair.Key<=9 && keyboard[(Key)((int)Key.Digit1+pair.Key-1)].wasPressedThisFrame) Selection=pair.Key;
                if(keyboard.tabKey.wasPressedThisFrame) {
                    var slots=spells.Keys.Concat(extra.Keys).OrderBy(n=>n).ToArray();
                    Selection=slots[(Array.IndexOf(slots,Selection)+1)%slots.Length];
                }
            }
#endif
            for(int i=shots.Count-1;i>=0;i--) shots[i]();
            if(Mouse.current?.leftButton.wasPressedThisFrame==true && Time.time>=ready && shots.Count<16) {
#if MODLAB_DIRECT && !UNITY_EDITOR
                if(extra.TryGetValue(Selection,out var item)) {
                    ready=Time.time+item.cooldown;
                    item.cast();
                    return;
                }
#endif
                ready=Time.time+.26f;
                Cast(spells[Selection]);
            }
        }

        void Cast(Element spell)
        {
            var orb=GameObject.CreatePrimitive(PrimitiveType.Sphere);
            orb.name=spell.label;
            orb.GetComponent<Collider>().enabled=false;
            orb.transform.SetParent(root.transform,false);
            orb.transform.localScale=Vector3.one*.22f;
            var mat=new Material(Resources.Load<Material>("LabSurface")) {color=ModelFactory.Tint(spell.color)};
            materials.Add(mat); mat.EnableKeyword("_EMISSION"); mat.SetColor("_EmissionColor",mat.color*2);
            orb.GetComponent<Renderer>().sharedMaterial=mat;
            var glow=orb.AddComponent<Light>(); glow.type=LightType.Point; glow.range=3; glow.color=mat.color; glow.intensity=3;
            Vector3 dir=eye.forward; orb.transform.position=eye.position+dir*.6f;
            float expires=Time.time+3;
            bool bounce=spell.action=="bounce",burst=false;
            Action tick=null;
            tick=()=>{
                if(Time.time>=expires || !orb) {
                    shots.Remove(tick); materials.Remove(mat); Object.Destroy(mat); Object.Destroy(orb);return;
                }
                if(burst) {orb.transform.localScale+=Vector3.one*(Time.deltaTime*6);return;}
                float distance=Mathf.Max(5,spell.speed)*Time.deltaTime;
                bool field=spell.action=="push" || spell.action=="pull";
                RaycastHit impact=default;
                if(!field && !Physics.SphereCast(orb.transform.position,.1f,dir,out impact,distance,~0,QueryTriggerInteraction.Ignore)) {
                    orb.transform.position+=dir*distance; return;
                }
                if(!field) {
                    orb.transform.position=impact.point+impact.normal*.12f;
                    if(bounce) {dir=Vector3.Reflect(dir,impact.normal);bounce=false;return;}
                }
                var center=orb.transform.position;
                var affected=new HashSet<Rigidbody>();
                foreach(var c in Physics.OverlapSphere(center,Mathf.Clamp(spell.radius,1,24))) {
                    var body=c.attachedRigidbody;
                    if(!body || body.isKinematic || !affected.Add(body)) continue;
                    if(spell.action=="ice") {body.linearVelocity=Vector3.zero;body.angularVelocity=Vector3.zero;body.Sleep();continue;}
                    var force=(body.worldCenterOfMass-center).normalized;
                    if(spell.action=="pull") force=-force;
                    body.AddForce((force+Vector3.up*.25f)*Mathf.Clamp(spell.strength,1,50),ForceMode.VelocityChange);
                }
                burst=true; expires=Time.time+.13f;
            };
            shots.Add(tick);
        }
        public void Dispose()
        {
            if(root) {root.SetActive(false);Object.Destroy(root);}
            foreach(var mat in materials) Object.Destroy(mat);
            shots.Clear();
        }
    }
}
