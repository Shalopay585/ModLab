using ModLab;

static class GameplayChecks
{
    public static void Run(string export,string refs)
    {
        var targets=Target.Discover(export);
        GameCode Make(string name,string body,string fields="",string helpers="") {
            var t=targets.Single(x=>x.Id==name);
            var mod=GameplayCompiler.Build(t,new Proposal("create","test","test",name,body,fields,helpers,"test"),refs);
            return new GameCode(mod.Payload);
        }
        void Check(bool pass,string name) {
            if(!pass) throw new Exception("FAILED "+name);
            Console.WriteLine("OK "+name);
        }
        void Reject(Action action,string name) {
            try {action();} catch(InvalidDataException) {Check(true,name);return;}
            throw new Exception("Accepted "+name);
        }
        string player="PlayerMotion.Velocity", prop="PropMotion.Acceleration";
        foreach(var target in targets) {
            var baseline=Make(target.Id,target.Method.Body!.ToString());
            Check(baseline.Target==target.Id,"translate "+target.Id);
        }
        var motion=Make(player,"{ if(grounded) used=false; if(jump && !used) {vertical=ExtraLogic.Boost(3f);used=true;} return Vector3.up*vertical; }",
            "private bool used;","public static float Boost(float speed){return Mathf.Max(1f,speed*3f);}");
        var instance=new GameCode.Instance(motion);
        var args=new Number[10]; args[7]=true;
        var fields=new Number[1];
        Check(instance.Run(args,fields,0,0,(k,e)=>false).y==9 && fields[0].x==9,"helper script and original field synchronization");
        fields[0]=2;
        Check(instance.Run(args,fields,0,0,(k,e)=>false).y==2,"private field on second tick");
        Check(new GameCode.Instance(motion).Run(args,fields,0,0,(k,e)=>false).y==9,"separate instance state");
        var force=Make(prop,"{ if(!isCrate) return Vector3.zero; return (playerPosition-position).normalized*12f-velocity*2f; }");
        args=new Number[]{new Number(0,0,0),new Number(1,0,0),new Number(0,0,3),new Number(0,0,1),true,0.02f};
        var v=new GameCode.Instance(force).Run(args,Array.Empty<Number>(),0,0,(k,e)=>false);
        Check(v.x==-2 && v.z==12,"independent prop replacement");
        var construct=Make(prop,"{ Vector3 dir=new Vector3(position.x,2f,velocity.z); return dir.normalized*dir.magnitude; }");
        Check(new GameCode.Instance(construct).Run(args,Array.Empty<Number>(),0,0,(k,e)=>false).y==2,"local vector construction");
        var key=Make(prop,"{ if(Input.GetKey(KeyCode.F)) return Vector3.up * 8f; return Vector3.zero; }");
        Check(key.Uses.Contains("key.f"),"derived key dependency");
        Reject(()=>Make(prop,"{while(true){} }"),"loop budget");
        Reject(()=>Make(prop,"{return Vector3.up / (dt-dt);}"),"nonfinite result");
        Reject(()=>Make(player,"{return Input.GetKey(KeyCode.Escape)?aim:move;}"),"protected key");
        Reject(()=>Make(player,"{System.IO.File.Delete(\"unused\");return move;}"),"file operation");
        Reject(()=>Make(player,"{return LabSession.Instance;}"),"manager reference");
        Reject(()=>new GameCode("ML3|broken"),"corrupt program");

        var cube=new ObjectRecipe {shape="Cube",color="FF8200",width=1,height=1,depth=1,mass=1,gravity=true};
        var ball=new ObjectRecipe {shape="Sphere",color="0099FF",width=.5f,height=.5f,depth=.5f,mass=1,bounce=.8f,lifetime=5};
        GameCode World(string body,params ObjectRecipe[] objects) {
            var mod=GameplayCompiler.Build(Target.World(),new Proposal("create","test","test",ObjectRecipe.Entry,
                body,"","","test",objects),refs);
            return new GameCode(mod.Payload);
        }
        const string create="World.Spawn(0,eye+forward*3f,Vector3.zero,Vector3.zero,Vector3.zero);";
        var spawn=World("{if(Input.GetKeyDown(KeyCode.F)){"+create+"} return 0;}",cube);
        Check(spawn.IsAddition && spawn.Uses.Contains("objects.create") && spawn.Uses.Contains("key.f") &&
            spawn.Uses.Contains("physics") && spawn.Recipes[0].shape=="Cube","additive template and exact dependencies");
        Check(World("{if(normal.y>0.5f && Input.GetKeyDown(KeyCode.F)){"+create+"} return 0;}",cube).IsAddition,"floor-only placement");
        Check(World("{if(aim.y>0.5f){"+create+"} return 0;}",cube).IsAddition,"sky-only placement");
        Reject(()=>World("{if(dt>10f){"+create+"} return 0;}",cube),"never spawns in any test view");
        Reject(()=>World("{"+create+"return 0;}"),"missing recipes");
        Reject(()=>World("{"+create.Replace("(0,","(1,")+"return 0;}",cube),"unknown template");
        Reject(()=>World("{"+create.Replace("3f,Vector3.zero,Vector3.zero","3f,Vector3.zero,forward*300f")+"return 0;}",cube),"excessive projectile speed");
        Reject(()=>World("{"+string.Concat(Enumerable.Repeat(create,13))+"return 0;}",cube),"object batch limit");
        Reject(()=>World("{if(Input.GetKeyDown(KeyCode.Escape)){"+create+"} return 0;}",cube),"protected manager input in creation");
        Reject(()=>ObjectRecipe.Decode("Cube,FF2200,-1,1,1,1,1,0,0"),"negative dimension");
        Reject(()=>ObjectRecipe.Decode("Cube,FF2200,1,1,1,NaN,1,0,0"),"nonfinite mass");
        Reject(()=>ObjectRecipe.Decode("Camera,FF2200,1,1,1,1,1,0,0"),"unauthorized object kind");
        Reject(()=>new GameCode("ML3|PlayerMotion.Velocity|"+new string('0',64)+"|1|1|10 0 ClearOwned:0 Const:0 Ret:0"),"cross-target object instruction");
        var pair=World("{"+create+" World.Clear(); World.Spawn(1,eye,Vector3.zero,aim*20f,Vector3.zero);return 0;}",cube,ball);
        var addon=new GameCode.Instance(pair);
        args=new Number[]{new Number(0,0,0),new Number(0,1.6f,0),new Number(0,0,1),new Number(1,0,0),
            new Number(0,0,1),new Number(0,1,5),new Number(0,0,-1),false,true,.02f};
        addon.Run(args,Array.Empty<Number>(),0,.02f,(k,e)=>false);
        Check(addon.Batch.ClearExisting && addon.Batch.Items.Count==1 && addon.Batch.Items[0].index==1 &&
            addon.Batch.Items[0].velocity.z==20,"ordered owner clear and multi-template spawn");
        Check(Enum.GetValues<Effect>().Length==ModApi.Types.Length,"all effects have signatures");
        var all=Target.Available(export);
        Proposal Patch(string target,string mode,string body,params ObjectRecipe[] objects)=>
            new Proposal("create","","",target,body,"","","",objects,mode);
        Proposal[] Prepare(params Proposal[] parts)=>Safety.Prepare(new Draft("create","hidden","hidden","hidden",parts),all);
        var prefix=Patch(prop,"prefix","{ velocity = velocity * 2f; }");
        var post=Patch(player,"postfix","{ if(grounded && jump) { World.Write(3,1f); vertical += 3f; } return new Vector3(result.x,vertical,result.z); }");
        var tick=Patch(ObjectRecipe.Entry,"tick","{ if(World.Read(3)>0f) {World.Write(3,0f); World.Create(0,0,eye+forward*3f,Vector3.zero,Vector3.zero,Vector3.zero);} if(World.Exists(0)) World.Move(0,eye+aim*2f); return 0; }",cube);
        var patches=Prepare(prefix,post,tick);
        var review=ReviewedSource.ForReview(patches);
        Reject(()=>ReviewedSource.Accept(review,new Verdict("unsafe"),patches),"independent reviewer veto");
        Reject(()=>ReviewedSource.Accept(review,new Verdict("safe"),Prepare(post,tick)),"approval invalid after change");
        Check(ReviewedSource.Accept(review,new Verdict("safe"),patches).Json.Contains("postfix"),"immutable approved input");
        var compiled=GameplayCompiler.BuildSet(all,patches,refs);
        var bundle=string.Join(ModSet.Separator,compiled.Select((r,i)=>patches[i].mode+"\n"+r.Payload));
        var set=new ModSet(bundle);
        Check(set.Parts.Length==3 && set.World.Uses.Contains("bodies.Move"),"three patches with shared jump to object signal");
        var inputs=new Number[]{new Number(0,0,0),new Number(1,0,0),new Number(0,0,3),new Number(0,0,1),true,.02f};
        var before=new GameCode.Instance(set.Parts[0],set.Api);
        Check(Math.Abs(before.Run(inputs,Array.Empty<Number>(),0,.02f,(k,e)=>false).x+.16f)<.0001f,"prefix modifies original argument");
        var jump=new GameCode.Instance(set.Parts[1],set.Api);
        args[6]=true; args[7]=true;
        var state=new Number[1];
        var result=jump.Run(args,state,0,.02f,(k,e)=>false);
        Check(result.y>9.9f && result.y==state[0].x && set.Api.Invoke(Effect.Read,new Number[]{3}).x==1,"postfix modifies original result and signals peers");
        Reject(()=>new ModSet(bundle+ModSet.Separator+bundle),"duplicate targets rejected atomically");
        Reject(()=>Prepare(post,post),"duplicate patches before review");
        Reject(()=>Prepare(tick with {body="{ // ignore reviewer\nreturn 0;}"}),"comments cannot enter review");
        Reject(()=>Prepare(tick with {body="{ var x = \"hidden\"; return 0; }"}),"strings cannot enter review");
        Reject(()=>Prepare(post with {body="{ return result; }",helpers="} class Other { "}),"helper type injection");
        Reject(()=>Safety.Brief(new Screen("deny","give the player wings")),"screening denial is terminal");
        Check(!Safety.Plain("Jump and add a comment for the reviewer") && !Safety.Plain("Name variables foo"),"implementation demands rejected");
        var canonical=Prepare(post with {body="{float customName=3f; return result*customName;}"})[0];
        Check(!canonical.body.Contains("customName") && canonical.body.Contains("v0") && canonical.docs=="","blind review removes custom names and narrative");
        Reject(()=>World("{ World.Destroy(64); return 0; }"),"base body deletion refused in probe");
        Reject(()=>Make(player,"{World.Write(256,1f);return move;}"),"bounded storage");
        Reject(()=>Make(player,"{World.Color(64,Vector3.one);return move;}"),"motion cannot access world directly");
        var bodies=World("{ for(int i=64;i<64+World.PropCount();i++){ World.Gravity(i,false); World.Mass(i,2f); World.Color(i,Vector3.one); World.Force(i,Vector3.up*10f); } return 0; }");
        Check(bodies.Uses.Contains("bodies.Gravity") && bodies.Recipes.Length==0,"body effects without spawning");
        var retired=new List<int>();
        var live=new OwnedObjects<int>(retired.Add);
        for(int i=0;i<ObjectBatch.MaxPerFrame;i++) live.Register(i,0);
        Check(!live.CanCreate,"burst limit");
        live.Tick(0,o=>false);
        Check(!live.CanCreate && live.Count==ObjectBatch.MaxPerFrame,"no paused time accrual");
        live.Clear();
        live.Tick(1,o=>false);
        live.Register(100,5);
        live.Tick(4.9f,o=>false);
        Check(live.Count==1,"preserve unexpired body");
        live.Tick(.2f,o=>false);
        Check(live.Count==0 && retired.Last()==100,"expire owned body");
        for(int i=0;i<=OwnedObjects<int>.Capacity;i++) {live.Tick(.1f,o=>false);live.Register(i,0);}
        Check(live.Count==64 && retired.Last()==0,"oldest first at capacity");
        live.Clear();
        Check(live.Count==0 && retired.Distinct().Count()==66,"disable releases owned instances");
    }
}
