#if MODLAB_DIRECT
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

// Separate, time-limited process. Only verified MDL1 bytes cross the renderer
// boundary. No Python, Blender, graphics driver or native image decoder here.
static partial class Author
{
    internal static int CpuViews(string[] args) {
        if(args.Length<4 || args[1] is not ("shape" or "material") ||
           !int.TryParse(args[3],out int focus) || focus<0 || focus>3 ||
           args.Length<4+focus || args.Length>36+focus || !args.Skip(4).Take(focus).All(Identifier))return 1;
        try {
            var bytes=ReadModel("..");
            if(Convert.ToHexString(SHA256.HashData(bytes))!=args[2])return 1;
            new MeshPreview(bytes,args[(4+focus)..]).Render(args[1],args[4..(4+focus)]);
            return 0;
        } catch(ModelIssue issue) {
            File.WriteAllText("issue.txt",issue.Message);
            return 2;
        }
    }

    sealed class MeshPreview
    {
        readonly record struct Vertex(Vector3 P,Vector3 N,Vector3 T,float Hand,Vector2 Uv);
        record Part(string Name,int Root,Vector3 Pivot,int Material,Vertex[] Vertices);
        record Maps(int Size,byte[] Data) {
            public Vector3 Sample(Vector2 uv,int channel,out float alpha) {
                int x=(int)((uv.X-MathF.Floor(uv.X))*Size)%Size;
                int y=(int)((uv.Y-MathF.Floor(uv.Y))*Size)%Size;
                int at=((channel*Size+y)*Size+x)*4;
                alpha=Data[at+3]/255f;
                return new Vector3(Data[at],Data[at+1],Data[at+2])/255;
            }
        }
        struct Box {
            public Vector3 Min=new(float.MaxValue),Max=new(float.MinValue);
            public Box() {}
            public void Add(Vector3 p) {Min=Vector3.Min(Min,p);Max=Vector3.Max(Max,p);}
            public Vector3 Center=>(Min+Max)*.5f;
            public float Extent=>(Max-Min).Length();
        }
        readonly Part[] parts;
        readonly Maps[] maps;
        readonly Joint?[] poses;
        Box bounds=new();
        readonly record struct Shot(Vector3 Direction,int Focus=-1,int Pose=0);

        public MeshPreview(byte[] bytes,string[] required) {
            using var r=new BinaryReader(new MemoryStream(bytes,false));
            int I()=>r.ReadInt32();
            float F()=>r.ReadSingle();
            Vector3 V()=>new(F(),F(),F());
            I();
            maps=new Maps[I()];
            for(int i=0;i<maps.Length;i++) {
                int side=I();
                maps[i]=new(side,r.ReadBytes(12*side*side));
            }
            parts=new Part[I()];
            poses=new Joint?[parts.Length];
            for(int i=0;i<parts.Length;i++) {
                string name=Encoding.ASCII.GetString(r.ReadBytes(I()));
                int parent=I(),slot=I();
                var pivot=V()+(parent<0?Vector3.Zero:parts[parent].Pivot);
                int root=parent<0?i:parts[parent].Root;
                var vertices=new Vertex[I()];
                parts[i]=new(name,root,pivot,slot,vertices);
                for(int j=0;j<vertices.Length;j++) {
                    var v=vertices[j]=new(V()+pivot,V(),V(),F(),new(F(),F()));
                    bounds.Add(v.P);
                    if(j%3==2) {
                        var a=vertices[j-2];var b=vertices[j-1];
                        if(Vector3.Dot(Vector3.Cross(b.P-a.P,v.P-a.P),a.N+b.N+v.N)<=0)
                            throw new ModelIssue("Check winding or degenerate triangles on "+name);
                    }
                }
            }
            for(int i=0;i<required.Length;i++) {
                var fields=required[i].Split(':');
                int at=Find(fields[0]);
                if(at<0 || parts[at].Root!=at || !Identifier(fields[0]))throw new ModelIssue("Include required unparented part "+fields[0]);
                if(fields.Length==1)continue;
                if(fields.Length!=4 || !float.TryParse(fields[3],System.Globalization.CultureInfo.InvariantCulture,out float amount))
                    throw new ModelIssue("Invalid pose");
                var joint=new Joint(fields[0],fields[1],fields[2],amount);
                PoseArguments([fields[0]],[joint]);
                poses[at]=joint;
            }
            if(bounds.Extent is <=.0001f or >=200)throw new ModelIssue("Check model dimensions in meters.");
        }

        int Find(string name)=>Array.FindIndex(parts,p=>p.Name==name);
        static Vector3 Unit(Vector3 n)=>n.LengthSquared()>1e-12f?Vector3.Normalize(n):Vector3.UnitY;
        static readonly Vector3 Angle=new(.7f,.57f,1);
        public void Render(string phase,string[] names) {
            var focus=names.Select(Find).Where(i=>i>=0).ToArray();
            if(focus.Length==0)focus=Enumerable.Range(0,Math.Min(3,parts.Length)).ToArray();
            var x=Vector3.UnitX;var y=Vector3.UnitY;var z=Vector3.UnitZ;
            if(phase=="shape") {
                var size=bounds.Max-bounds.Min;
                File.WriteAllText("measurements.json",JsonSerializer.Serialize(new {
                    width=size.X,depth=size.Z,height=size.Y,baseZ=bounds.Min.Y
                }));
                Sheet("profiles",2,360,[new(z),new(-z),new(x),new(-x)]);
                Sheet("angles",2,360,[new(y),new(-y),new(Angle),new(new(-.7f,.44f,-1))]);
                if(poses.Any(s=>s!=null))Sheet("details",3,400,[new(Angle),new(Angle,-1,1),new(Angle,-1,2)]);
                else Sheet("details",focus.Length,400,focus.Select(i=>new Shot(Angle,i)).ToArray());
            } else {
                Sheet("finish",1,768,[new(Angle)],true);
                Sheet("surface",2,448,[new(Angle,focus[0]),new(new(-1,.28f,.4f),focus[0])],true);
                var pixels=new byte[512*128*maps.Length*3];
                for(int i=0;i<maps.Length;i++)
                    for(int v=0;v<128;v++)
                        for(int u=0;u<128;u++) {
                            var uv=new Vector2(u+.5f,v+.5f)/128;
                            var m=maps[i];
                            var metal=m.Sample(uv,2,out float gloss);
                            int start=((maps.Length-1-i)*128+v)*512+u;
                            Pixel(pixels,start,m.Sample(uv,0,out _));
                            Pixel(pixels,start+128,new(1-gloss));
                            Pixel(pixels,start+256,new(metal.X));
                            Pixel(pixels,start+384,m.Sample(uv,1,out _));
                        }
                SaveFrame("channels.png",pixels,512,128*maps.Length);
            }
        }
        static void Pixel(byte[] rgb,int i,Vector3 color) {
            color=Vector3.Clamp(color,Vector3.Zero,Vector3.One)*255;
            rgb[i*3]=(byte)color.X;rgb[i*3+1]=(byte)color.Y;rgb[i*3+2]=(byte)color.Z;
        }
        void Sheet(string name,int columns,int side,Shot[] shots,bool material=false) {
            int width=columns*side,height=side*(shots.Length/columns);
            var rgb=new byte[width*height*3];
            Array.Fill(rgb,(byte)54);
            var depth=new float[side*side];
            for(int i=0;i<shots.Length;i++) {
                Console.WriteLine($"MODLAB_PREVIEW {name} {i+1}");
                var shot=shots[i];
                var view=Unit(shot.Direction);
                var right=Unit(Vector3.Cross(view,Math.Abs(view.Y)>.99f?-Vector3.UnitZ:Vector3.UnitY));
                var up=Vector3.Cross(right,view);
                var box=bounds;
                if(shot.Focus>=0) {
                    box=new();
                    foreach(var v in parts[shot.Focus].Vertices)box.Add(v.P);
                }
                float scale=side/(1.1f*Math.Max(box.Extent,bounds.Extent*.07f));
                Array.Fill(depth,float.MinValue);
                int offset=(height-side-i/columns*side)*width+i%columns*side;
                foreach(var part in parts) {
                    var turn=Matrix4x4.Identity;
                    if(poses[part.Root] is {} joint && shot.Pose!=0) {
                        var axis=joint.axis switch {"X"=>Vector3.UnitX,"Y"=>Vector3.UnitY,_=>Vector3.UnitZ};
                        float distance=joint.amount*shot.Pose*.5f;
                        var origin=parts[part.Root].Pivot;
                        if(joint.motion=="slide")turn=Matrix4x4.CreateTranslation(axis*distance);
                        if(joint.motion=="hinge")turn=Matrix4x4.CreateTranslation(-origin)*
                            Matrix4x4.CreateFromAxisAngle(axis,distance*MathF.PI/180)*Matrix4x4.CreateTranslation(origin);
                    }
                    Vector3 Project(Vertex v) {
                        var p=Vector3.Transform(v.P,turn)-box.Center;
                        return new(side*.5f+scale*Vector3.Dot(p,right),side*.5f+scale*Vector3.Dot(p,up),Vector3.Dot(p,view));
                    }
                    for(int j=0;j<part.Vertices.Length;j+=3) {
                        var a=part.Vertices[j];var b=part.Vertices[j+1];var c=part.Vertices[j+2];
                        var p=Project(a);var q=Project(b);var r=Project(c);
                        var min=Vector3.Min(p,Vector3.Min(q,r));var max=Vector3.Max(p,Vector3.Max(q,r));
                        var u=q-p;var v=r-p;
                        float det=u.X*v.Y-v.X*u.Y;
                        if(Math.Abs(det)<1e-6f)continue;
                        for(int y=Math.Max(0,(int)min.Y);y<=Math.Min(side-1,(int)max.Y);y++)
                            for(int x=Math.Max(0,(int)min.X);x<=Math.Min(side-1,(int)max.X);x++) {
                                float dx=x+.5f-p.X,dy=y+.5f-p.Y;
                                float wb=(dx*v.Y-dy*v.X)/det,wc=(dy*u.X-dx*u.Y)/det,wa=1-wb-wc;
                                if(wa<0 || wb<0 || wc<0)continue;
                                float z=p.Z+u.Z*wb+v.Z*wc;
                                if(z<=depth[y*side+x])continue;
                                depth[y*side+x]=z;
                                var n=Unit(Vector3.TransformNormal(a.N*wa+b.N*wb+c.N*wc,turn));
                                Vector3 color=new(.47f,.49f,.53f);
                                float metal=0,gloss=.3f;
                                if(material) {
                                    var map=maps[part.Material];
                                    var uv=a.Uv*wa+b.Uv*wb+c.Uv*wc;
                                    color=map.Sample(uv,0,out _);
                                    color*=color;
                                    metal=map.Sample(uv,2,out gloss).X;
                                    var t=Unit(a.T*wa+b.T*wb+c.T*wc);
                                    var bump=map.Sample(uv,1,out _)*2-Vector3.One;
                                    n=Unit(t*bump.X+Vector3.Cross(n,t)*(a.Hand*bump.Y)+n*bump.Z);
                                }
                                var key=Unit(view+up-right);
                                var fill=Unit(right+up*.35f-view*.25f);
                                float diffuse=.18f+.8f*Math.Max(0,Vector3.Dot(key,n))+.4f*Math.Max(0,Vector3.Dot(fill,n));
                                float Highlight(Vector3 light)=>MathF.Pow(Math.Max(0,Vector3.Dot(n,Unit(view+light))),6+180*gloss*gloss);
                                var lightColor=color*diffuse*(1-.68f*metal)+Vector3.Lerp(new(.04f),color,metal)*
                                    ((Highlight(key)+Highlight(fill))*(.5f+gloss*2));
                                Pixel(rgb,offset+y*width+x,Vector3.SquareRoot(lightColor));
                            }
                    }
                }
            }
            SaveFrame(name+".png",rgb,width,height);
        }
    }
}
#endif
