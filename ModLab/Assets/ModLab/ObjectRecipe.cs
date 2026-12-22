using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ModLab
{
    // The same descriptor reader is used by the compiler, service, tests and offline player.
    public sealed class ObjectRecipe
    {
        public const string Entry="WorldScript.Tick";
        public static readonly string[] Inputs={"feet","eye","forward","right","aim","hit","normal","fire","grounded","dt"};
        public static readonly string Signature=Digest("objects.1 "+Entry+" "+string.Join(" ",Inputs));
        public static string Digest(string text)
        {
            using var sha=SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(text))).Replace("-","");
        }
        public string shape {get;set;}="";
        public string color {get;set;}="";
        public float width {get;set;}
        public float height {get;set;}
        public float depth {get;set;}
        public float mass {get;set;}
        public bool gravity {get;set;}
        public float bounce {get;set;}
        public float lifetime {get;set;}

        static InvalidDataException Bad()=>new InvalidDataException("Invalid object recipe. Check shape, color, dimensions, mass, bounce and lifetime.");
        static bool Between(float value,float min,float max)=>value>=min && value<=max;
        public void Validate()
        {
            if (shape!="Cube" && shape!="Sphere" && shape!="Capsule" && shape!="Cylinder") throw Bad();
            if(color==null || color.Length!=6 || !color.All(Uri.IsHexDigit) ||
               !Between(width,.1f,5) || !Between(height,.1f,5) || !Between(depth,.1f,5) ||
               !(mass==0 || Between(mass,.1f,100)) || (mass==0 && gravity) ||
               !Between(bounce,0,1) || !(lifetime==0 || Between(lifetime,.1f,300))) throw Bad();
            if(shape=="Sphere" && (width!=height || width!=depth)) throw Bad();
            if((shape=="Capsule" || shape=="Cylinder") && (width!=depth || height<width)) throw Bad();
        }
        public string Label=>shape+(mass==0?" (static)":gravity?" (physics)":" (no gravity)");
        public string Encode()
        {
            Validate();
            return FormattableString.Invariant($"{shape},{color},{width:R},{height:R},{depth:R},{mass:R},{(gravity?1:0)},{bounce:R},{lifetime:R}");
        }
        public static ObjectRecipe Decode(string token)
        {
            if(token.Length>160) throw Bad();
            var p=token.Split(',');
            if(p.Length!=9 || (p[6]!="0" && p[6]!="1")) throw Bad();
            float Read(int i) {
                if(!float.TryParse(p[i],NumberStyles.Float,CultureInfo.InvariantCulture,out float value)) throw Bad();
                return value;
            }
            var r=new ObjectRecipe {shape=p[0],color=p[1],width=Read(2),height=Read(3),depth=Read(4),
                mass=Read(5),gravity=p[6]=="1",bounce=Read(7),lifetime=Read(8)};
            r.Validate();
            return r;
        }
        public static string Header(ObjectRecipe[] recipes)
        {
            if(recipes==null || recipes.Length<1 || recipes.Length>8 || recipes.Any(r=>r==null)) throw Bad();
            return "OBJ1 "+string.Join(" ",recipes.Select(r=>r.Encode()))+"\n";
        }
    }

    public readonly struct ObjectRequest
    {
        public readonly int index,slot;
        public readonly Number position,rotation,velocity,spin;
        public ObjectRequest(Number id,Number pos,Number angles,Number speed,Number angular,ObjectRecipe[] recipes,int slot=-1)
        {
            if(id.vector || id.x<0 || id.x>=recipes.Length || id.x!=(int)id.x ||
               !pos.vector || !angles.vector || !speed.vector || !angular.vector)
                throw new InvalidDataException("Invalid object arguments or template index.");
            this.slot=slot;
            index=(int)id.x;
            pos.Check(10000); angles.Check(36000); speed.Check(80); angular.Check(50);
            if(speed.Length>80.01f || angular.Length>50.01f ||
                (recipes[index].mass==0 && (speed.Length>0 || angular.Length>0)))
                throw new InvalidDataException("Invalid object speed or static body motion.");
            position=pos; rotation=angles; velocity=speed; spin=angular;
        }
    }

    public sealed class ObjectBatch
    {
        public const int MaxPerFrame=12;
        public readonly List<ObjectRequest> Items=new List<ObjectRequest>(MaxPerFrame);
        public bool ClearExisting {get;private set;}
        public void Begin() {Items.Clear();ClearExisting=false;}
        public void Clear() {Items.Clear();ClearExisting=true;}
        internal void Add(ObjectRequest request)
        {
            if(Items.Count>=MaxPerFrame) throw new InvalidDataException("Too many objects in one frame.");
            Items.Add(request);
        }
    }

    // Update only on active gameplay ticks. A dropped request never waits for the next frame.
    public sealed class OwnedObjects<T>
    {
        public const int Capacity=64;
        readonly List<(T item,float end)> live=new List<(T,float)>();
        readonly Action<T> retire;
        float time,credit=ObjectBatch.MaxPerFrame;
        public int Count=>live.Count;
        public OwnedObjects(Action<T> destroy) {retire=destroy;}
        void Remove(int i) {retire(live[i].item);live.RemoveAt(i);}
        public void Forget(T item) {
            int index=live.FindIndex(x=>ReferenceEquals(x.item,item));
            if(index>=0) Remove(index);
        }
        public void Clear() {while(live.Count>0) Remove(live.Count-1);}
        public void Tick(float dt,Predicate<T> lost)
        {
            time+=dt;
            credit=Math.Min(ObjectBatch.MaxPerFrame,credit+dt*20);
            for(int i=live.Count-1;i>=0;i--)
                if(time>=live[i].end || lost(live[i].item)) Remove(i);
        }
        public bool CanCreate=>credit>=1;
        public void Register(T item,float lifetime)
        {
            if(!CanCreate) throw new InvalidOperationException("Object rate exceeded.");
            credit--;
            if(live.Count==Capacity) Remove(0);
            live.Add((item,lifetime==0?float.PositiveInfinity:time+lifetime));
        }
    }
}
