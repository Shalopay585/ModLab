using System;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using Object=UnityEngine.Object;

namespace ModLab
{
    // This trusted layer owns every Unity handle. Scripts only describe their own output.
    internal sealed class WorldRuntime : IDisposable,ModApi.Scene
    {
        readonly GameCode.Instance script;
        readonly GameObject root;
        readonly GameObject[] prototypes;
        readonly Material[] materials;
        readonly PhysicsMaterial[] contacts;
        readonly ObjectRecipe[] recipes;
        readonly Collider[] overlaps=new Collider[16];
        readonly Number[] inputs=new Number[ObjectRecipe.Inputs.Length];
        readonly OwnedObjects<GameObject> live;
        public int Count=>live.Count;
        public string Notice {get;private set;}="";
        float noticeUntil;

        readonly GameObject[] slots=new GameObject[OwnedObjects<GameObject>.Capacity];
        readonly System.Collections.Generic.List<Rigidbody> props;
        readonly System.Collections.Generic.List<Action> undo=new System.Collections.Generic.List<Action>();
        readonly System.Collections.Generic.List<PhysicsMaterial> overrides=new System.Collections.Generic.List<PhysicsMaterial>();
        const int MaxRays=32;
        int rayBudget=MaxRays;
        void Watch(GameObject item,bool original)
        {
            var hit=item.AddComponent<Impact>();
            if(!original) return;
            var body=item.GetComponent<Rigidbody>();
            var renderer=item.GetComponent<Renderer>();
            var collider=item.GetComponent<Collider>();
            var old=new MaterialPropertyBlock();
            renderer.GetPropertyBlock(old);
            var mass=body.mass;
            var drag=body.linearDamping;
            var angular=body.angularDamping;
            var gravity=body.useGravity;
            var mat=collider.sharedMaterial;
            var scale=item.transform.localScale;
            undo.Add(()=>{
                if(hit) Release(hit);
                if(!body) return;
                body.mass=mass;
                body.linearDamping=drag;
                body.angularDamping=angular;
                body.useGravity=gravity;
                renderer.SetPropertyBlock(old);
                item.transform.localScale=scale;
                collider.sharedMaterial=mat;
            });
        }
        int Lookup(GameObject obj) {
            for(int i=0;i<slots.Length;i++) if(slots[i]==obj) return i;
            for(int i=0;i<props.Count;i++) if(props[i] && props[i].gameObject==obj) return slots.Length+i;
            return -1;
        }
        GameObject Resolve(int id)
        {
            if(id<slots.Length) return slots[id];
            var prop=props[id-slots.Length];
            return prop?prop.gameObject:null;
        }

        public Number Invoke(Effect op,Number[] a)
        {
            if(op==Effect.PropCount) return props.Count;
            if(op==Effect.Ground) return inputs[8];
            if(op==Effect.Jump) return Keyboard.current?.spaceKey.wasPressedThisFrame==true;
            if(op==Effect.Sprint) return Keyboard.current?.leftShiftKey.isPressed==true;
            if(op>=Effect.Mouse && op<=Effect.MouseUp) {
                int index=ModApi.Index(a[0],3);
                var mouse=Mouse.current;
                if(mouse==null) return false;
                var key=index==0?mouse.leftButton:index==1?mouse.rightButton:mouse.middleButton;
                return op==Effect.Mouse?key.isPressed:op==Effect.MouseDown?key.wasPressedThisFrame:key.wasReleasedThisFrame;
            }
            if(op>=Effect.RayPoint && op<=Effect.RayId) {
                if(--rayBudget<0) throw new InvalidDataException("Raycast budget exceeded.");
                Vector3 from=V(a[0]),dir=V(a[1]).normalized;
                if(Vector3.Distance(from,V(inputs[0]))>75) throw new InvalidDataException("Ray origin too far away.");
                bool found=Physics.Raycast(from,dir,out var hit,75,~0,QueryTriggerInteraction.Ignore);
                if(op==Effect.RayId) return found?Lookup(hit.collider.gameObject):-1;
                return Router.Pack(op==Effect.RayPoint?(found?hit.point:from+dir*75):(found?hit.normal:Vector3.zero));
            }
            if(op==Effect.Create) {
                int slot=ModApi.Index(a[0],slots.Length);
                script.Batch.Add(new ObjectRequest(a[1],a[2],a[3],a[4],a[5],recipes,slot));
                return 0;
            }
            if(op==Effect.Exists && (a[0].x<0 || a[0].x>=slots.Length+props.Count)) return false;
            int id=ModApi.Index(a[0],slots.Length+props.Count);
            // Public prop IDs follow the owned slots. The backing list starts at zero.
            var obj=Resolve(id);
            if(op==Effect.Exists) return obj!=null;
            if(op==Effect.Destroy && id>=slots.Length) throw new InvalidDataException("Cannot delete a base prop.");
            if(!obj) return ModApi.Types[(int)op][0]=='v'?new Number(0,0,0):new Number(0);
            var t=obj.transform;
            var body=obj.GetComponent<Rigidbody>();
            var v=V(a[1]);
            switch(op) {
                case Effect.Destroy: live.Forget(obj); break;
                case Effect.IsCrate: return id>=slots.Length && obj.name=="Movable crate";
                case Effect.Position: return Router.Pack(t.position);
                case Effect.Rotation: return Router.Pack(t.eulerAngles);
                case Effect.Touching: return obj.GetComponent<Impact>().Recent;
                case Effect.Contact: return Router.Pack(obj.GetComponent<Impact>().Normal);
                case Effect.GetScale: return Router.Pack(t.localScale);
                case Effect.Scale:
                    t.localScale=new Vector3(Mathf.Clamp(v.x,.1f,5),Mathf.Clamp(v.y,.1f,5),Mathf.Clamp(v.z,.1f,5));
                    break;
                case Effect.Move:
                    if((v-V(inputs[0])).sqrMagnitude>75*75) break;
                    if(body) body.position=v;
                    else t.position=v;
                    break;
                case Effect.Rotate:
                    if(body) body.rotation=Quaternion.Euler(v);
                    else t.rotation=Quaternion.Euler(v);
                    break;
                case Effect.GetColor: case Effect.Color:
                    var r=obj.GetComponent<Renderer>();
                    var block=new MaterialPropertyBlock();
                    r.GetPropertyBlock(block);
                    if(op==Effect.GetColor) {
                        Color c=block.isEmpty?r.sharedMaterial.color:block.GetColor("_BaseColor");
                        return new Number(c.r,c.g,c.b);
                    }
                    block.SetColor("_BaseColor",new Color(Mathf.Clamp01(v.x),Mathf.Clamp01(v.y),Mathf.Clamp01(v.z)));
                    r.SetPropertyBlock(block);
                    break;
                case Effect.Bounce:
                    var collider=obj.GetComponent<Collider>();
                    var mat=collider.sharedMaterial;
                    if(!mat || !overrides.Contains(mat)) {
                        mat=mat?Object.Instantiate(mat):new PhysicsMaterial("Mod bounce");
                        overrides.Add(mat);
                        collider.sharedMaterial=mat;
                    }
                    mat.bounceCombine=PhysicsMaterialCombine.Maximum;
                    mat.bounciness=Mathf.Clamp01(v.x);
                    break;
                case Effect.Velocity: return Router.Pack(body?body.linearVelocity:Vector3.zero);
                case Effect.Spin: return Router.Pack(body?body.angularVelocity:Vector3.zero);
                case Effect.SetVelocity: if(body) body.linearVelocity=Vector3.ClampMagnitude(v,80); break;
                case Effect.SetSpin: if(body) body.angularVelocity=Vector3.ClampMagnitude(v,50); break;
                case Effect.Force: if(body) body.linearVelocity=Vector3.ClampMagnitude(body.linearVelocity+Vector3.ClampMagnitude(v,100)*Time.deltaTime,80); break;
                case Effect.Torque: if(body) body.angularVelocity=Vector3.ClampMagnitude(body.angularVelocity+Vector3.ClampMagnitude(v,100)*Time.deltaTime,50); break;
                case Effect.Gravity: if(body) body.useGravity=v.x!=0; break;
                case Effect.Mass: if(body) body.mass=Mathf.Clamp(v.x,.1f,100); break;
                case Effect.Drag: if(body) body.linearDamping=Mathf.Clamp(v.x,0,100); break;
                case Effect.AngularDrag: if(body) body.angularDamping=Mathf.Clamp(v.x,0,100); break;
                case Effect.GetGravity: return body && body.useGravity;
                case Effect.GetMass: return body?body.mass:0;
                case Effect.GetDrag: return body?body.linearDamping:0;
                case Effect.GetAngularDrag: return body?body.angularDamping:0;
                default: throw new InvalidDataException("Unknown world operation.");
            }
            return 0;
        }

        void Retire(GameObject item)
        {
            if(item) {
                int index=Array.IndexOf(slots,item);
                if(index>=0) slots[index]=null;
                var mat=item.GetComponent<Collider>().sharedMaterial;
                if(mat && overrides.Remove(mat)) Release(mat);
            }
            Remove(item);
        }
        public WorldRuntime(ModSet set,System.Collections.Generic.List<Rigidbody> bodies)
        {
            var code=set.World;
            props=bodies;
            live=new OwnedObjects<GameObject>(Retire);
            set.Api.World=this;
            if(!code.IsAddition) throw new InvalidDataException("Expected an additive mod.");
            script=new GameCode.Instance(code,set.Api);
            recipes=code.Recipes;
            prototypes=new GameObject[recipes.Length];
            materials=new Material[recipes.Length];
            contacts=new PhysicsMaterial[recipes.Length];
            var surface=Resources.Load<Material>("LabSurface");
            if(!surface) throw new InvalidDataException("Missing base material.");
            root=new GameObject("Mod objects");
            try {
                foreach(var body in props) if(body) Watch(body.gameObject,true);
                for(int i=0;i<recipes.Length;i++) {
                    var r=recipes[i];
                    r.Validate();
                    var type=(PrimitiveType)Enum.Parse(typeof(PrimitiveType),r.shape);
                    var obj=GameObject.CreatePrimitive(type);
                    obj.SetActive(false);
                    obj.transform.SetParent(root.transform,false);
                    prototypes[i]=obj;
                    obj.name="Mod "+r.shape;
                    float factor=(type==PrimitiveType.Cylinder || type==PrimitiveType.Capsule) ? .5f : 1f;
                    obj.transform.localScale=new Vector3(r.width,r.height*factor,r.depth);
                    if(!ColorUtility.TryParseHtmlString("#"+r.color,out var tint)) throw new InvalidDataException("Invalid object color.");
                    materials[i]=new Material(surface) {color=tint};
                    obj.GetComponent<Renderer>().sharedMaterial=materials[i];
                    contacts[i]=new PhysicsMaterial("Mod contact") {
                        bounciness=r.bounce, bounceCombine=PhysicsMaterialCombine.Maximum
                    };
                    obj.GetComponent<Collider>().sharedMaterial=contacts[i];
                    if(r.mass>0) {
                        var body=obj.AddComponent<Rigidbody>();
                        body.mass=r.mass;
                        body.useGravity=r.gravity;
                        body.maxAngularVelocity=50;
                        body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
                    }
                }
            } catch {Dispose();throw;}
        }

        static void Release(Object item)
        {
#if UNITY_EDITOR
            if(!Application.isPlaying) {Object.DestroyImmediate(item);return;}
#endif
            Object.Destroy(item);
        }

        static void Remove(GameObject obj)
        {
            if(!obj) return;
            obj.SetActive(false);
            Release(obj);
        }

        static Vector3 V(Number n)=>new Vector3(n.x,n.y,n.z);
        void Warn(string text) {Notice=text;noticeUntil=Time.time+2;}
        // Repeated drops can stack above earlier items from this mod. Never lift through
        // the player or a level collider. A projectile must keep its original trajectory.
        bool FindSpace(ref Vector3 center,Vector3 half,Quaternion rotation,bool stack)
        {
            float start=center.y;
            for(int pass=0;pass<8;pass++) {
                int count=Physics.OverlapBoxNonAlloc(center,half,overlaps,rotation,~0,QueryTriggerInteraction.Ignore);
                if(count==0) return true;
                if(!stack || count==overlaps.Length) return false;
                float next=center.y;
                for(int i=0;i<count;i++) {
                    var other=overlaps[i];
                    if(other.transform.parent!=root.transform) return false;
                    next=Mathf.Max(next,other.bounds.max.y+half.y+.025f);
                }
                if(next<=center.y || next-start>6) return false;
                center.y=next;
            }
            return false;
        }

        public void Tick(LabPlayer player)
        {
            if(Time.time>=noticeUntil) Notice="";
            live.Tick(Time.deltaTime,o=>!o || o.transform.position.y < -30 || o.transform.position.sqrMagnitude>40000);
            var eye=player.View;
            var actor=eye.parent;
            var found=Physics.Raycast(eye.position,eye.forward,out var hit,60);
            inputs[0]=Router.Pack(actor.position);
            inputs[1]=Router.Pack(eye.position);
            inputs[2]=Router.Pack(actor.forward);
            inputs[3]=Router.Pack(actor.right);
            inputs[4]=Router.Pack(eye.forward);
            inputs[5]=Router.Pack(found?hit.point:eye.position+eye.forward*60);
            inputs[6]=Router.Pack(found?hit.normal:Vector3.zero);
            inputs[7]=Mouse.current?.leftButton.wasPressedThisFrame==true;
            inputs[8]=player.Grounded;
            inputs[9]=Time.deltaTime;
            rayBudget=MaxRays;
            script.Run(inputs,Array.Empty<Number>(),Time.time,Time.deltaTime,Router.KeyState);
            var batch=script.Batch;
            if(batch.ClearExisting) live.Clear();
            foreach(var cmd in batch.Items) {
                if(!live.CanCreate) {Warn("Object rate limit reached");break;}
                if(cmd.slot>=0 && slots[cmd.slot]) continue;
                var recipe=recipes[cmd.index];
                var center=V(cmd.position);
                var rotation=Quaternion.Euler(V(cmd.rotation));
                if((center-actor.position).sqrMagnitude>75*75) {Warn("That location is too far away");continue;}
                // Allow resting contact but never materialize inside the player or another collider.
                var half=new Vector3(recipe.width,recipe.height,recipe.depth)*.495f;
                bool stack=recipe.mass>0 && cmd.velocity.Length==0 && cmd.rotation.Length==0;
                if(!FindSpace(ref center,half,rotation,stack) || (center-actor.position).sqrMagnitude>75*75) {
                    Warn("Spawn blocked. Move or aim at an open space.");
                    continue;
                }
                Notice="";
                var item=Object.Instantiate(prototypes[cmd.index],center,rotation,root.transform);
                live.Register(item,recipe.lifetime);
                if(cmd.slot>=0) slots[cmd.slot]=item;
                Watch(item,false);
                item.SetActive(true);
                if(batch.Items.Count>1) Physics.SyncTransforms();
                if(item.TryGetComponent<Rigidbody>(out var body)) {
                    body.linearVelocity=V(cmd.velocity);
                    body.angularVelocity=V(cmd.spin);
                }
            }
        }

        public void Dispose()
        {
            live.Clear();
            foreach(var restore in undo) restore();
            foreach(var mat in overrides) if(mat) Release(mat);
            Remove(root);
            foreach(var mat in materials) if(mat) Release(mat);
            foreach(var mat in contacts) if(mat) Release(mat);
        }
    }
}
