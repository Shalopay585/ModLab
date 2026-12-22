#if MODLAB_DIRECT
using ModLab;

static partial class Author
{
    // Work on reviewed data only. Never modify source assets or signed bytes. Keep the same part names,
    // transforms and triangles. Each material contains three aligned RGBA maps followed by mesh data.
    static void FitModels(Binary binary,byte[][] images,ModelResult[] models,Action<string,string> log,CancellationToken token,long limit=PackageLimit) {
        long Total()=>PayloadSize(binary,images)+models.Sum(m=>1+4*((m.Data.LongLength+2)/3));
        if(Total()<=limit || models.Length==0) return;
        var plans=new List<(int model,int material,int side)>();
        for(int i=0;i<models.Length;i++) {
            var data=models[i].Data;
            ModelAsset.Verify(data);
            int count=BitConverter.ToInt32(data,4),offset=8;
            for(int m=0;m<count;m++) {
                int side=BitConverter.ToInt32(data,offset);
                plans.Add((i,m,side));
                offset+=4+12*side*side;
            }
        }
        long excess=Total()-limit;
        while(excess>0) {
            int largest=plans.Max(p=>p.side);
            if(largest<=64) break;
            int index=plans.FindIndex(p=>p.side==largest);
            var cell=plans[index];
            plans[index]=(cell.model,cell.material,cell.side/2);
            excess-=12L*largest*largest; // 3/4 of 12 bytes per pixel, Base64 included
        }
        for(int i=0;i<models.Length;i++) {
            token.ThrowIfCancellationRequested();
            var old=models[i];
            var sizes=plans.Where(p=>p.model==i).OrderBy(p=>p.material).Select(p=>p.side).ToArray();
            var data=ReduceMaps(old.Data,sizes);
            if(data.Length==old.Data.Length) continue;
            ModelAsset.Verify(data);
            models[i]=old with {Data=data};
            log("model-mips",$"{old.Key} {old.Data.Length} => {data.Length}");
        }
    }
    static byte[] ReduceMaps(byte[] input,int[] sides) {
        using var output=new MemoryStream();
        using var writer=new BinaryWriter(output);
        int at=8;
        writer.Write(input,0,at);
        foreach(int side in sides) {
            int size=BitConverter.ToInt32(input,at);
            at+=4;
            writer.Write(side);
            int step=size/side;
            if(step==1) {
                writer.Write(input,at,12*size*size);
                at+=12*size*size;
                continue;
            }
            for(int map=0;map<3;map++,at+=size*size*4)
                for(int y=0;y<size;y+=step) for(int x=0;x<size;x+=step) {
                    double r=0,g=0,b=0,a=0;
                    for(int v=y;v<y+step;v++) for(int u=x;u<x+step;u++) {
                        int p=at+4*(v*size+u);
                        double Channel(byte c)=>map==0?Linear[c]:c;
                        r+=Channel(input[p]);g+=Channel(input[p+1]);b+=Channel(input[p+2]);a+=input[p+3];
                    }
                    double n=step*step;
                    r/=n;g/=n;b/=n;a/=n;
                    if(map==0) {
                        double Encode(double c)=>255*(c<.0031308?12.92*c:1.055*Math.Pow(c,1/2.4)-.055);
                        r=Encode(r);g=Encode(g);b=Encode(b);
                    } else if(map==1) {
                        r-=127.5;g-=127.5;b-=127.5;
                        double len=Math.Sqrt(r*r+g*g+b*b);
                        if(len<1) {r=g=0;b=len=1;}
                        r=127.5*(r/len+1);g=127.5*(g/len+1);b=127.5*(b/len+1);
                    }
                    byte Pack(double c)=>(byte)Math.Clamp(Math.Round(c),0,255);
                    writer.Write(Pack(r));writer.Write(Pack(g));writer.Write(Pack(b));writer.Write(Pack(a));
                }
        }
        writer.Write(input,at,input.Length-at);
        return output.ToArray();
    }
    static readonly double[] Linear=Enumerable.Range(0,256).Select(i=>i/255.0)
        .Select(x=>x<=.04045?x/12.92:Math.Pow((x+.055)/1.055,2.4)).ToArray();
}
#endif
