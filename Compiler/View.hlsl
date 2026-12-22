// Camera-local inputs. Positive Y points up in world space. Depth is metres along the ray.
Texture2D<float4> sceneTex:register(t0);
Texture2D<float4> raysTex:register(t1);
Texture2D<float4> tree:register(t2);
SamplerState linearClamp:register(s0);
cbuffer Frame:register(b0) {
    float time; float2 pixel; float nodeCount;
    float3 eye; float unused;
    float3 sun; float unused2;
    float3 sunlight; float unused3;
    float4 control; float4 tint;
#ifdef EXTENDED_FIELD
    float4 pathCorner,pathRight,pathDown;
    float4 liveSize,liveStep,liveParameters[16];
#endif
};
float3 Scene(float2 uv) { return sceneTex.SampleLevel(linearClamp,uv,0).rgb; }
float4 RayData(float2 uv) { return raysTex.SampleLevel(linearClamp,uv,0); }
float3 World(float2 uv) {
    float4 info=RayData(uv);
    return eye+normalize(info.xyz)*info.w;
}
float3 Normal(float2 uv) {
    float3 p=World(uv);
    float3 a=World(uv+float2(pixel.x,0))-p, b=p-World(uv-float2(pixel.x,0));
    float3 c=World(uv+float2(0,pixel.y))-p, d=p-World(uv-float2(0,pixel.y));
    float3 n=normalize(cross(dot(a,a)<dot(b,b)?a:b,dot(c,c)<dot(d,d)?c:d)+float3(0,1e-9,0));
    return dot(n,eye-p)<0?-n:n;
}
float Hash(float p) { return frac(frac(p*.1031)*(frac(p*.1031)+33.33)*(frac(p*.1031)*2+17.21)); }
float Noise3(float3 p) {
    float3 i=floor(p), f=frac(p); f=f*f*(3-2*f);
    float n=dot(i,float3(1,157,113));
    float4 x=frac((n+float4(0,157,113,270))*.1031);
    float4 y=frac(x+.1031);
    float4 z=lerp(frac(x*(x+33.33)*(x*2+17.21)),frac(y*(y+33.33)*(y*2+17.21)),f.x);
    return lerp(lerp(z.x,z.y,f.y),lerp(z.z,z.w,f.y),f.z);
}
float Fbm(float3 p) {
    float v=0;
    [unroll] for(int j=0;j<4;j++) {
        v+=Noise3(p)*(.5333333/(1<<j));
        p=float3(.8*p.x-.6*p.y,.6*p.x+.8*p.y,p.z).yzx*2.04+float3(11,3,21);
    }
    return v;
}
#ifdef EXTENDED_FIELD
#define FIELD_SIZE uint3(liveSize.xyz)
int3 GridSize(){return int3(liveSize.xyz);}
int Substep(){return (int)liveStep.x;}
int Steps(){return (int)liveStep.y;}
int Passes(){return (int)liveStep.z;}
float4 Param(int index){return liveParameters[clamp(index,0,15)];}
#endif
#ifndef FIELD_SIZE
#define FIELD_SIZE uint3(64,64,64)
#endif
float Delta(){return unused;}
int Phase(){return (int)unused2;}
bool Initial(){return unused3>.5;}
#ifdef VOLUME_KERNEL
Texture3D<float4> priorField : register(t3);
float4 Previous(float3 q) { return priorField.SampleLevel(linearClamp,q,0); }
RWTexture3D<float4> volumeOutput : register(u0);
Texture3D<float4> auxInput:register(t4);
Texture3D<float4> extraInput:register(t5);
RWTexture3D<float4> auxOutput:register(u1);
RWTexture3D<float4> extraOutput:register(u2);
RWBuffer<int> accumulator:register(u3);
float4 PreviousAux(float3 q){return auxInput.SampleLevel(linearClamp,q,0);}
float4 PreviousExtra(float3 q){return extraInput.SampleLevel(linearClamp,q,0);}
float4 LoadCell(int3 q){return priorField.Load(int4(q,0));}
float4 LoadAux(int3 q){return auxInput.Load(int4(q,0));}
float4 LoadExtra(int3 q){return extraInput.Load(int4(q,0));}
#ifdef EXTENDED_FIELD
Texture3D<float4> detailInput:register(t6);
Texture3D<float4> mistInput:register(t7);
Texture3D<float4> driftInput:register(t8);
RWTexture3D<float4> detailOutput:register(u4);
RWTexture3D<float4> mistOutput:register(u5);
RWTexture3D<float4> driftOutput:register(u6);
RWBuffer<int> reductions:register(u7);
float4 PreviousDetail(float3 q){return detailInput.SampleLevel(linearClamp,q,0);}
float4 PreviousMist(float3 q){return mistInput.SampleLevel(linearClamp,q,0);}
float4 PreviousDrift(float3 q){return driftInput.SampleLevel(linearClamp,q,0);}
float4 LoadDetail(int3 q){return detailInput.Load(int4(q,0));}
float4 LoadMist(int3 q){return mistInput.Load(int4(q,0));}
float4 LoadDrift(int3 q){return driftInput.Load(int4(q,0));}
void ReportAdd(int k,int v){if(k>=0 && k<64)InterlockedAdd(reductions[k],v);}
void ReportMax(int k,int v){if(k>=0 && k<64)InterlockedMax(reductions[k],v);}
int Offset(int3 q){int3 s=GridSize();return 16*(q.x+s.x*(q.y+s.y*q.z));}
void ScatterOne(int3 q,int c,int v){
    if(any(q<0)||any(q>=GridSize())||c<0||c>15||v==0)return;
    InterlockedAdd(accumulator[Offset(q)+c],v);
}
int ReadOne(int3 q,int c){
    if(any(q<0)||any(q>=GridSize())||c<0||c>15)return 0;
    return accumulator[Offset(q)+c];
}
void AddFour(int3 q,int c,int4 v){
    ScatterOne(q,c,v.x);ScatterOne(q,c+1,v.y);ScatterOne(q,c+2,v.z);ScatterOne(q,c+3,v.w);
}
int4 ReadFour(int3 q,int c){return int4(ReadOne(q,c),ReadOne(q,c+1),ReadOne(q,c+2),ReadOne(q,c+3));}
void ScatterB(int3 q,int4 v){AddFour(q,4,v);}
void ScatterC(int3 q,int4 v){AddFour(q,8,v);}
void ScatterD(int3 q,int4 v){AddFour(q,12,v);}
int4 GatherB(int3 q){return ReadFour(q,4);}
int4 GatherC(int3 q){return ReadFour(q,8);}
int4 GatherD(int3 q){return ReadFour(q,12);}
#else
int Offset(int3 q){int3 s=int3(FIELD_SIZE);return 4*(q.x+s.x*(q.y+s.y*q.z));}
#endif
void Scatter(int3 q,int4 v){
    if(any(q<0)||any(q>=int3(FIELD_SIZE)))return;
    int k=Offset(q);
    InterlockedAdd(accumulator[k],v.x);InterlockedAdd(accumulator[k+1],v.y);
    InterlockedAdd(accumulator[k+2],v.z);InterlockedAdd(accumulator[k+3],v.w);
}
int4 Gather(int3 q){
    if(any(q<0)||any(q>=int3(FIELD_SIZE)))return 0;
    int k=Offset(q);
    return int4(accumulator[k],accumulator[k+1],accumulator[k+2],accumulator[k+3]);
}
void Generate(float3 uvw, inout float4 voxel, inout float4 aux, inout float4 extra
#ifdef EXTENDED_FIELD
    , inout float4 detail, inout float4 mist, inout float4 drift
#endif
) {
    // FIELD_BODY
}
[numthreads(4,4,4)]
void main(uint3 id:SV_DispatchThreadID) {
    if(any(id>=FIELD_SIZE)) return;
    float4 voxel=0,aux=0,extra=0;
#ifdef EXTENDED_FIELD
    float4 detail=0,mist=0,drift=0;
    Generate((float3(id)+.5)/float3(FIELD_SIZE),voxel,aux,extra,detail,mist,drift);
    detailOutput[id]=all(isfinite(detail))?clamp(detail,-65504,65504):0;
    mistOutput[id]=all(isfinite(mist))?clamp(mist,-65504,65504):0;
    driftOutput[id]=all(isfinite(drift))?clamp(drift,-65504,65504):0;
#else
    Generate((float3(id)+.5)/float3(FIELD_SIZE),voxel,aux,extra);
#endif
    volumeOutput[id]=all(isfinite(voxel))?clamp(voxel,-65504,65504):0;
#ifdef MULTI_FIELD
    auxOutput[id]=all(isfinite(aux))?clamp(aux,-65504,65504):0;
    extraOutput[id]=all(isfinite(extra))?clamp(extra,-65504,65504):0;
#endif
}
#else
Texture3D<float4> volumeInput : register(t3);
float4 Field(float3 uvw) { return volumeInput.SampleLevel(linearClamp,uvw,0); }
Texture3D<float4> auxInput:register(t4);
Texture3D<float4> extraInput:register(t5);
Texture2D<float4> dxrImage:register(t6);
#ifdef EXTENDED_FIELD
Texture3D<float4> detailInput:register(t7);
Texture3D<float4> mistInput:register(t8);
Texture3D<float4> driftInput:register(t9);
Texture2D<float4> reconstructedImage:register(t10);
float4 Reconstructed(float2 q) {
    uint w,h;
    reconstructedImage.GetDimensions(w,h);
    return w>0 ? float4(reconstructedImage.SampleLevel(linearClamp,saturate(q),0).rgb,1) : 0;
}
float4 FieldDetail(float3 q){return detailInput.SampleLevel(linearClamp,q,0);}
float4 FieldMist(float3 q){return mistInput.SampleLevel(linearClamp,q,0);}
float4 FieldDrift(float3 q){return driftInput.SampleLevel(linearClamp,q,0);}
#endif
float4 HardwarePath(float2 q) {
    // DXR always starts at the top-left viewport ray. URP can present an
    // inverted render texture. Derive orientation from camera rays so the
    // correction also works with camera roll and intermediate targets.
    float3 forward=RayData(float2(.5,.5)).xyz;
    float3 right=RayData(float2(.8,.5)).xyz;
    float3 down=RayData(float2(.5,.8)).xyz;
    if(dot(cross(right,down),forward)>0) q.y=1-q.y;
    return dxrImage.SampleLevel(linearClamp,q,0);
}
float4 FieldAux(float3 q){return auxInput.SampleLevel(linearClamp,q,0);}
float4 FieldExtra(float3 q){return extraInput.SampleLevel(linearClamp,q,0);}
float4 NodeData(int k) { return tree.Load(int3(k&1023,k>>10,0)); }
struct Hit { float distance; float3 normal; float3 color; float3 position; float found; };
Hit Trace(float3 origin,float3 direction,float limit) {
    Hit h=(Hit)0; h.distance=max(0,limit);
    float3 rd=normalize(direction);
    float3 inv=rcp(rd+float3(1e-8,1e-8,1e-8));
    int index=0;
    [loop] for(int visit=0;visit<(int)nodeCount && index<(int)nodeCount;visit++) {
        float4 low=NodeData(index),high=NodeData(index+1);
        float3 l=(low.xyz-origin)*inv,r=(high.xyz-origin)*inv;
        float3 nearT=min(l,r),farT=max(l,r);
        if(max(max(nearT.x,nearT.y),max(nearT.z,0)) > min(min(farT.x,farT.y),min(farT.z,h.distance))) {
            index=(int)low.w; continue;
        }
        index+=2;
        [loop] for(int j=0;j<(int)high.w && j<4;j++,index+=4) {
            float3 a=NodeData(index).xyz,e=NodeData(index+1).xyz,f=NodeData(index+2).xyz;
            float3 p=cross(rd,f),s=origin-a,q=cross(s,e);
            float det=dot(e,p);
            if(abs(det)<1e-7) continue;
            float u=dot(s,p)/det,v=dot(rd,q)/det,t=dot(f,q)/det;
            if(t>.005 && t<h.distance && u>=0 && v>=0 && u+v<=1) {
                h.distance=t; h.found=1;h.normal=normalize(cross(e,f))*sign(det);
                h.color=NodeData(index+3).rgb;h.position=origin+t*rd;
            }
        }
    }
    return h;
}
float SunVisibility(float3 p) { return 1-Trace(p,sun,300).found; }
float3 Reflection(float3 p,float3 dir,float3 n,float3 sky) {
    Hit h=Trace(p+n*.035,reflect(dir,n),240);
    if(!h.found) return sky;
    return h.color*(float3(.18,.21,.25)+sunlight*saturate(dot(h.normal,sun))*SunVisibility(h.position+h.normal*.03));
}
float CloudDensity(float3 p,float bottom,float thickness,float cover,float2 wind,float size) {
    float y=(p.y-bottom)/thickness;
    if(y<=0 || y>=1) return 0;
    float3 q=float3(p.x+wind.x*time,p.y*.85,p.z+wind.y*time)/size;
    float profile=smoothstep(0,.13,y)*(1-smoothstep(.52,1,y));
    float cell=Fbm(q);
    float shape=cell-(.82-.51*cover)-(1-profile)*.32;
    if(shape<=0) return 0;
    return saturate((shape-.075*Noise3(q*8))*5.5)*profile;
}
// Use the same advected density for ground shadows and shafts in the lower atmosphere.
float CloudLight(float3 p,float bottom,float thickness,float cover,float2 wind,float size) {
    if(sun.y<=.01 || p.y>=bottom+thickness) return 1;
    float a=max(0,(bottom-p.y)/sun.y),b=(bottom+thickness-p.y)/sun.y;
    float extinction=0;
    [loop] for(int i=0;i<5;i++) {
        float t=lerp(a,b,(i+.5)/5);
        extinction+=CloudDensity(p+sun*t,bottom,thickness,saturate(cover),wind,max(size,1));
    }
    return exp(-extinction*1.8/max(.25,sun.y));
}
// Beer-Lambert integration. The author defines extinction and illumination at a world point.
void Medium(float3 p,float3 ray,float t,inout float density,inout float3 light) {
    // VOLUME_BODY
}
float4 March(float3 ray,float start,float end,int steps) {
    float3 accum=0;float trans=1;
    if(end<=start) return 0;
    steps=clamp(steps,1,512);
    float dt=(end-start)/steps;
    [loop] for(int i=0;i<steps;i++) {
        float t=start+(i+.5)*dt;
        float density=0;float3 light=sunlight;
        Medium(eye+ray*t,ray,t,density,light);
        float a=1-exp(-clamp(density,0,100)*dt);
        accum+=max(light,0)*(trans*a);trans*=1-a;
        if(trans<.01) break;
    }
    return float4(accum/max(.0001,1-trans),1-trans);
}
float4 Clouds(float3 ray,float depth,float bottom,float thickness,float cover,float2 wind,float size) {
    thickness=max(1,thickness);size=max(1,size);cover=saturate(cover);
    float2 range=(float2(bottom,bottom+thickness)-eye.y)/(abs(ray.y)>.0001?ray.y:.0001);
    float a=max(0,min(range.x,range.y)),b=min(min(depth,7000),max(range.x,range.y));
    if(b<=a) return 0;
    float dt=(b-a)/36;
    float3 result=0;float trans=1;
    float mu=saturate(dot(ray,sun));
    float scatter=.6+.55*pow(mu,5)+2.4*pow(mu,50);
    [loop] for(int i=0;i<36;i++) {
        float3 p=eye+ray*(a+dt*(i+.5));
        float d=CloudDensity(p,bottom,thickness,cover,wind,size);
        if(d<.003) continue;
        float shadow=CloudDensity(p+sun*thickness*.14,bottom,thickness,cover,wind,size)
            +CloudDensity(p+sun*thickness*.42,bottom,thickness,cover,wind,size)*.65;
        float3 ambient=lerp(float3(.17,.22,.31),float3(.6,.68,.81),saturate((p.y-bottom)/thickness));
        float3 lit=ambient+sunlight*(exp(-2.7*shadow)*scatter*(.66+.34*saturate(sun.y)));
        float alpha=1-exp(-d*dt*9/thickness);
        result+=lit*(trans*alpha);trans*=1-alpha;
        if(trans<.012) break;
    }
    float fade=1-smoothstep(2500,7000,a);
    return float4(result/max(.0001,1-trans),(1-trans)*fade);
}
float4 Over(float4 front,float4 back) {
    float alpha=front.a+back.a*(1-front.a);
    return float4((front.rgb*front.a+back.rgb*back.a*(1-front.a))/max(.0001,alpha),alpha);
}
#ifdef STREAM_VIEW
float4 main(float4 pos:SV_Position,out float surfaceDepth:SV_Target1):SV_Target {
    surfaceDepth=65504;
#else
float4 main(float4 pos:SV_Position):SV_Target {
#endif
    float2 uv=pos.xy*pixel;
    float4 data=RayData(uv);
    float depth=data.w;
    float3 ray=normalize(data.xyz);
    float3 world=eye+ray*depth;
    float3 scene=Scene(uv);
    float4 layer=0;
    // PIXEL_BODY
    if(!all(isfinite(layer))) return 0;
    return float4(clamp(layer.rgb,0,64),saturate(layer.a));
}
#endif
