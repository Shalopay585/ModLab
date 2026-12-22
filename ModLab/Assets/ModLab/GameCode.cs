using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ModLab
{
    // Values are copied. There are no object references, pointers or callable addresses.
    public readonly struct Number
    {
        public readonly float x,y,z;
        public readonly bool vector;
        internal readonly int slot;
        internal Number(Number v,int i) { x=v.x;y=v.y;z=v.z;vector=v.vector;slot=i+1; }
        public Number(float scalar) {x=scalar; y=z=0; vector=false;slot=0;}
        public Number(float a,float b,float c) {x=a;y=b;z=c;vector=true;slot=0;}
        public static implicit operator Number(float x)=>new Number(x);
        public static implicit operator Number(bool b)=>new Number(b?1:0);
        public float Length => (float)Math.Sqrt(Dot(this,this));
        public Number Scale(float k)=>vector?new Number(x*k,y*k,z*k):new Number(x*k);
        public Number Plus(Number b)=>vector || b.vector?new Number(x+b.x,y+b.y,z+b.z):new Number(x+b.x);
        public static float Dot(Number a,Number b)=>a.x*b.x+a.y*b.y+a.z*b.z;
        public Number Unit()=>Length>0.00001f?Scale(1/Length):new Number(0,0,0);
        public void Check(float limit=10000000) {
            if (!(Math.Abs(x)<=limit && Math.Abs(y)<=limit && Math.Abs(z)<=limit))
                throw new InvalidDataException("Invalid or excessive numeric result.");
        }
    }

    // The signature table is shared by the compiler, validator, simulation and player.
    // v=Vector3, f=float, i=int, b=bool, -=void. The first character is the result.
    public enum Effect {
        Read, Write, Vector, StoreVector,
        Create, Exists, Destroy, Position, Rotation, Velocity, Spin, SetVelocity, SetSpin,
        Force, Torque, Move, Rotate, Color, Scale, Gravity, Mass, Drag, AngularDrag,
        PropCount, IsCrate, Touching, Contact, RayPoint, RayNormal, RayId,
        GetMass, GetGravity, GetDrag, GetAngularDrag, GetScale, GetColor, Bounce,
        Mouse, MouseDown, MouseUp, Ground, Jump, Sprint
    }

    public sealed class ModApi
    {
        public static readonly string[] Types={
            "fi","-if","vi","-iv",
            "-iivvvv","bi","-i","vi","vi","vi","vi","-iv","-iv",
            "-iv","-iv","-iv","-iv","-iv","-iv","-ib","-if","-if","-if",
            "i","bi","bi","vi","vvv","vvv","ivv",
            "fi","bi","fi","fi","vi","vi","-if",
            "bi","bi","bi","b","b","b"
        };
        public interface Scene { Number Invoke(Effect op,Number[] args); }
        public Scene World=null!;
        readonly Number[] values=new Number[256];
        readonly Number[] vectors=new Number[256];
        public static int Index(Number value,int size) {
            if(value.vector || value.x<0 || value.x>=size || value.x!=(int)value.x)
                throw new InvalidDataException("Index outside the mod's storage.");
            return (int)value.x;
        }
        public Number Invoke(Effect op,Number[] args) {
            if(op>Effect.StoreVector) {
                if(World!=null) return World.Invoke(op,args);
                throw new InvalidDataException("Missing scene capability.");
            }
            int i=Index(args[0],256);
            if(op==Effect.Write) values[i]=args[1].x;
            if(op==Effect.StoreVector) vectors[i]=args[1];
            return op==Effect.Vector?new Number(vectors[i].x,vectors[i].y,vectors[i].z):values[i];
        }
        public static string Use(Effect op) {
            if(op<=Effect.StoreVector) return "mod.memory";
            if(op>=Effect.Mouse) return "input."+op;
            if(op==Effect.Create) return "objects.create";
            if(op==Effect.Destroy) return "objects.destroyOwn";
            if(op>=Effect.RayPoint && op<=Effect.RayId) return "physics.raycast";
            return "bodies."+op;
        }
    }

    public sealed class ModSet
    {
        public readonly GameCode[] Parts;
        public readonly string[] Modes;
        public readonly ModApi Api=new ModApi();
        public GameCode World=>Parts.FirstOrDefault(p=>p.IsAddition)!;
        public const string Separator="\n~\n";
        public ModSet() { Parts=Array.Empty<GameCode>(); Modes=Array.Empty<string>(); }
        public ModSet(string payload) {
            if(string.IsNullOrEmpty(payload) || payload.Length>196608) throw new InvalidDataException("Invalid package size.");
            var blocks=payload.Split(new[]{Separator},StringSplitOptions.None);
            if(blocks.Length>8) throw new InvalidDataException("Too many patches.");
            Parts=new GameCode[blocks.Length];
            Modes=new string[blocks.Length];
            var targets=new HashSet<string>();
            for(int i=0;i<blocks.Length;i++) {
                int end=blocks[i].IndexOf('\n');
                if(end<1 || end>8) throw new InvalidDataException("Missing patch mode.");
                string mode=Modes[i]=blocks[i].Substring(0,end);
                var part=Parts[i]=new GameCode(blocks[i].Substring(end+1));
                if(!targets.Add(part.Target) || (part.IsAddition ? mode!="tick" :
                    mode!="prefix" && mode!="postfix" && mode!="replace")) throw new InvalidDataException("Invalid or duplicate patch.");
            }
        }
    }

    public sealed class GameCode
    {
        public enum Op {
            Const,Arg,Load,Store,Field,Set,This,Pop,Dup,Ret,Call,
            Br,Brtrue,Brfalse,Beq,Bne,Bgt,Bge,Blt,Ble,Ceq,Cgt,Clt,
            Add,Sub,Mul,Div,Rem,Neg,And,Or,Xor,Int,
            Address,Construct,Vec,X,Y,Z,Length,Length2,Unit,Dot,Cross,Distance,Limit,Lerp,LerpRaw,Approach,
            Abs,Min,Max,Clamp,Clamp01,Sign,Sin,Cos,Tan,Atan2,Sqrt,Pow,Floor,Ceil,Round,Exp,
            Key,Pressed,Released,Time,Delta,Spawn,ClearOwned,Api,SetArg
        }
        public struct Instruction {
            public Op op;
            public int n;
            public float value;
        }
        sealed class Function {
            public int args,locals;
            public Instruction[] code=Array.Empty<Instruction>();
        }
        readonly Function[] functions;
        public readonly string Target,Signature;
        public readonly ObjectRecipe[] Recipes;
        public bool IsAddition=>Target==ObjectRecipe.Entry;
        public readonly int Fields,BaseFields;
        public int Arguments => functions[0].args;
        public readonly string[] Uses;
        public string[] Dependencies(string[] names)
        {
            if(names.Length!=Arguments) throw Bad();
            var inputs=functions[0].code.Where(x=>x.op==Op.Arg).Select(x=>x.n).Distinct().OrderBy(i=>i);
            return Uses.Concat(inputs.Select(i=>"input."+names[i])).ToArray();
        }
        public delegate bool ReadKey(int key,Op edge);
        static InvalidDataException Bad()=>new InvalidDataException("Invalid gameplay program.");
        static int Count(string s,int max) {
            if(!int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out int n) || n<0 || n>max) throw Bad();
            return n;
        }

        // Flat, bounded format. Revalidate the entire instruction stream on each side.
        public GameCode(string text)
        {
            if(string.IsNullOrEmpty(text) || text.Length>64000) throw Bad();
            Recipes=Array.Empty<ObjectRecipe>();
            if(text.StartsWith("OBJ1 ",StringComparison.Ordinal)) {
                int end=text.IndexOf('\n');
                if(end<6 || end>1300) throw Bad();
                var items=text.Substring(5,end-5).Split(' ');
                if(items.Length>8) throw Bad();
                Recipes=items.Select(ObjectRecipe.Decode).ToArray();
                text=text.Substring(end+1);
            }
            string[] parts=text.Split('|');
            if(parts.Length<6 || parts.Length>13 || parts[0]!="ML3") throw Bad();
            Target=parts[1]; Signature=parts[2];
            BaseFields=Count(parts[3],16);
            Fields=Count(parts[4],32);
            if(Fields<BaseFields || Target.Length>100 || Signature.Length!=64) throw Bad();
            functions=new Function[parts.Length-5];
            var uses=new SortedSet<string>(StringComparer.Ordinal) {Target+".inputs"};
            if(!IsAddition && Recipes.Length>0) throw Bad();
            if(IsAddition) {
                if(Signature!=ObjectRecipe.Signature || BaseFields!=0) throw Bad();
                if(Recipes.Length>0) uses.Add("objects.create");
                if(Recipes.Any(r=>r.mass>0)) uses.Add("physics");
            }
            bool creates=false;
            if(BaseFields>0) uses.Add(Target.Split('.')[0]+".state");
            for(int i=0;i<functions.Length;i++) {
                var tokens=parts[i+5].Split(' ');
                if(tokens.Length<3 || tokens.Length>1026) throw Bad();
                var fn=functions[i]=new Function {args=Count(tokens[0],20),locals=Count(tokens[1],32),
                    code=new Instruction[tokens.Length-2]};
                for(int j=0;j<fn.code.Length;j++) {
                    string[] t=tokens[j+2].Split(':');
                    if(t.Length!=2 || !Enum.TryParse(t[0],false,out Op op) || !Enum.IsDefined(typeof(Op),op)) throw Bad();
                    int n=0;
                    float value=0;
                    if(op==Op.Const) {
                        if(!float.TryParse(t[1],NumberStyles.Float,CultureInfo.InvariantCulture,out value) || !(Math.Abs(value)<=1000000)) throw Bad();
                    } else {
                        int max=0;
                        if(op==Op.Arg || op==Op.SetArg) max=fn.args-1;
                        if(op==Op.Api) max=ModApi.Types.Length-1;
                        if(op==Op.Load || op==Op.Store || op==Op.Address) max=fn.locals-1;
                        if(op==Op.Field || op==Op.Set) max=Fields-1;
                        if(op==Op.Call) max=functions.Length-1;
                        if(op>=Op.Br && op<=Op.Ble) max=fn.code.Length-1;
                        if(op==Op.Key || op==Op.Pressed || op==Op.Released) max=122;
                        n=Count(t[1],max);
                        if((op==Op.Spawn || op==Op.ClearOwned) && !IsAddition) throw Bad();
                        if(op==Op.Api) {
                            var effect=(Effect)n;
                            if(!IsAddition && effect>Effect.StoreVector) throw Bad();
                            if(effect==Effect.Create) creates=true;
                            uses.Add(ModApi.Use(effect));
                        }
                        if(op==Op.Spawn) creates=true;
                        if(op==Op.ClearOwned) uses.Add("objects.clearOwn");
                        if(op==Op.Call && n<=i) throw Bad();
                        if(op==Op.Key || op==Op.Pressed || op==Op.Released) {
                            if(n<97) throw Bad();
                            uses.Add("key."+((char)n));
                        }
                        if(op==Op.Time || op==Op.Delta) uses.Add("clock");
                    }
                    fn.code[j]=new Instruction {op=op,n=n,value=value};
                }
            }
            if(IsAddition && (creates!=(Recipes.Length>0) || Arguments!=ObjectRecipe.Inputs.Length || (!creates && !uses.Any(u=>u.StartsWith("bodies.") || u=="mod.memory")) )) throw Bad();
            Uses=uses.ToArray();
        }

        public sealed class Instance
        {
            readonly GameCode program;
            public readonly ObjectBatch Batch=new ObjectBatch();
            readonly Number[] state=new Number[32],pending=new Number[32];
            readonly Number[] memory=new Number[8*128];
            int remaining,calls;
            float time,delta;
            ReadKey keys=(k,e)=>false;
            readonly ModApi api;
            readonly Number[] buffer=new Number[6];
            public Instance(GameCode code,ModApi shared=null!) {program=code;api=shared??new ModApi();}

            public Number Run(Number[] args,Number[] fields,float now,float dt,ReadKey read)
            {
                if(args.Length!=program.Arguments || fields.Length!=program.BaseFields) throw Bad();
                Batch.Begin();
                Array.Copy(state,pending,32);
                Array.Copy(fields,pending,fields.Length);
                Array.Copy(args,memory,args.Length);
                time=now;delta=dt;keys=read;remaining=16384;calls=256;
                Number result=Execute(0);
                result.Check(10000);
                for(int i=0;i<program.Fields;i++) pending[i].Check(10000);
                Array.Copy(pending,state,32);
                Array.Copy(pending,fields,fields.Length);
                return result;
            }

            Number Execute(int index)
            {
                var fn=program.functions[index];
                int start=index*128,local=start+20,stack=local+32,sp=stack,pc=0;
                Array.Clear(memory,local,fn.locals);
                Number Pop() { if(sp<=stack) throw Bad(); return memory[--sp]; }
                void Push(Number v) { if(sp>=stack+64) throw Bad(); v.Check(); memory[sp++]=v; }
                while(--remaining>=0) {
                    if(pc<0 || pc>=fn.code.Length) throw Bad();
                    var line=fn.code[pc++];
                    int n=line.n;
                    var op=line.op;
                    Number a,b,c;
                    switch(op) {
                        case Op.Const: Push(line.value); break;
                        case Op.This: Push(0); break;
                        case Op.Arg: Push(memory[start+n]); break;
                        case Op.SetArg: memory[start+n]=Pop(); break;
                        case Op.Api:
                            if(--calls<0) throw new InvalidDataException("Effect budget exceeded.");
                            string signature=ModApi.Types[n];
                            for(int i=signature.Length-2;i>=0;i--) {
                                var item=Pop();
                                if((signature[i+1]=='v')!=item.vector) throw Bad();
                                buffer[i]=item;
                            }
                            var output=api.Invoke((Effect)n,buffer);
                            if(signature[0]!='-') Push(output);
                            break;
                        case Op.Load: Push(memory[local+n]); break;
                        case Op.Store: memory[local+n]=Pop(); break;
                        case Op.Field: Pop(); Push(pending[n]); break;
                        case Op.Set: a=Pop(); Pop(); pending[n]=a; break;
                        case Op.Pop: Pop(); break;
                        case Op.Dup: a=Pop(); Push(a); Push(a); break;
                        case Op.Ret: if(sp!=stack+1) throw Bad(); return Pop();
                        case Op.Call:
                            for(int i=program.functions[n].args-1;i>=0;i--) memory[n*128+i]=Pop();
                            Push(Execute(n)); break;
                        case Op.Br: pc=n; break;
                        case Op.Brtrue: if(Pop().x!=0) pc=n; break;
                        case Op.Brfalse: if(Pop().x==0) pc=n; break;
                        case Op.Beq: case Op.Bne: case Op.Bgt: case Op.Bge: case Op.Blt: case Op.Ble:
                            b=Pop(); a=Pop();
                            if(op==Op.Beq?a.x==b.x:op==Op.Bne?a.x!=b.x:op==Op.Bgt?a.x>b.x:
                                op==Op.Bge?a.x>=b.x:op==Op.Blt?a.x<b.x:a.x<=b.x) pc=n;
                            break;
                        case Op.Ceq: Push(Pop().x==Pop().x); break;
                        case Op.Cgt: Push(Pop().x<Pop().x); break;
                        case Op.Clt: Push(Pop().x>Pop().x); break;
                        case Op.Add: b=Pop(); Push(Pop().Plus(b)); break;
                        case Op.Sub: b=Pop(); Push(Pop().Plus(b.Scale(-1))); break;
                        case Op.Neg: Push(Pop().Scale(-1)); break;
                        case Op.Mul: b=Pop(); a=Pop(); Push(b.vector?b.Scale(a.x):a.Scale(b.x)); break;
                        case Op.Div: b=Pop(); Push(Pop().Scale(1/b.x)); break;
                        case Op.Rem: b=Pop(); Push(Pop().x%b.x); break;
                        case Op.And: Push((int)Pop().x & (int)Pop().x); break;
                        case Op.Or: Push((int)Pop().x | (int)Pop().x); break;
                        case Op.Xor: Push((int)Pop().x ^ (int)Pop().x); break;
                        case Op.Int: Push((int)Pop().x); break;
                        case Op.Address: Push(new Number(memory[local+n],n)); break;
                        case Op.Construct:
                            c=Pop(); b=Pop(); a=Pop();
                            int dest=Pop().slot-1;
                            if(dest<0 || dest>=fn.locals) throw Bad();
                            memory[local+dest]=new Number(a.x,b.x,c.x);
                            break;
                        case Op.Vec: c=Pop(); b=Pop(); Push(new Number(Pop().x,b.x,c.x)); break;
                        case Op.X: Push(Pop().x); break;
                        case Op.Y: Push(Pop().y); break;
                        case Op.Z: Push(Pop().z); break;
                        case Op.Length: Push(Pop().Length); break;
                        case Op.Length2: a=Pop(); Push(Number.Dot(a,a)); break;
                        case Op.Unit: Push(Pop().Unit()); break;
                        case Op.Dot: Push(Number.Dot(Pop(),Pop())); break;
                        case Op.Cross: b=Pop(); a=Pop(); Push(new Number(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x)); break;
                        case Op.Distance: b=Pop(); Push(Pop().Plus(b.Scale(-1)).Length); break;
                        case Op.Limit: b=Pop(); a=Pop(); Push(a.Length>b.x?a.Unit().Scale(b.x):a); break;
                        case Op.Lerp: case Op.LerpRaw: case Op.Approach:
                            c=Pop(); b=Pop(); a=Pop();
                            var diff=b.Plus(a.Scale(-1));
                            float t=op==Op.Lerp?Math.Max(0,Math.Min(1,c.x)):op==Op.LerpRaw?c.x:
                                diff.Length<=c.x?1:c.x/diff.Length;
                            Push(a.Plus(diff.Scale(t))); break;
                        case Op.Abs: Push(Math.Abs(Pop().x)); break;
                        case Op.Min: Push(Math.Min(Pop().x,Pop().x)); break;
                        case Op.Max: Push(Math.Max(Pop().x,Pop().x)); break;
                        case Op.Clamp: c=Pop(); b=Pop(); Push(Math.Min(c.x,Math.Max(b.x,Pop().x))); break;
                        case Op.Clamp01: Push(Math.Max(0,Math.Min(1,Pop().x))); break;
                        case Op.Sign: Push(Pop().x<0?-1:1); break;
                        case Op.Sin: Push((float)Math.Sin(Pop().x)); break;
                        case Op.Cos: Push((float)Math.Cos(Pop().x)); break;
                        case Op.Tan: Push((float)Math.Tan(Pop().x)); break;
                        case Op.Atan2: b=Pop(); Push((float)Math.Atan2(Pop().x,b.x)); break;
                        case Op.Sqrt: Push((float)Math.Sqrt(Pop().x)); break;
                        case Op.Exp: Push((float)Math.Exp(Pop().x)); break;
                        case Op.Pow: b=Pop(); Push((float)Math.Pow(Pop().x,b.x)); break;
                        case Op.Floor: Push((float)Math.Floor(Pop().x)); break;
                        case Op.Ceil: Push((float)Math.Ceiling(Pop().x)); break;
                        case Op.Round: Push((float)Math.Round(Pop().x)); break;
                        case Op.Key: case Op.Pressed: case Op.Released: Push(keys!=null && keys(n,op)); break;
                        case Op.Spawn:
                            var spin=Pop(); var speed=Pop(); var rotation=Pop(); var position=Pop();
                            Batch.Add(new ObjectRequest(Pop(),position,rotation,speed,spin,program.Recipes));
                            break;
                        case Op.ClearOwned: Batch.Clear(); break;
                        case Op.Time: Push(time); break;
                        case Op.Delta: Push(delta); break;
                        default: throw Bad();
                    }
                }
                throw new InvalidDataException("Gameplay instruction limit exceeded.");
            }
        }
    }
}
