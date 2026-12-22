// RTXPT scene bridge. The compiler expands pinned NVIDIA ranges only.
// RayQuery traces the private triangle acceleration structure for every ray.
static const float K_PI=3.14159265359, M_PI=K_PI, K_2PI=2*K_PI, K_1_PI=1/K_PI;
float square(float a){return a*a;}
// INTRO 1-219
// INTRO 244-250
#define SHARC_UPDATE 1
#define SHARC_QUERY 1
#define SHARC_MATERIAL_DEMODULATION 1
#define SHARC_SEPARATE_EMISSIVE 1
#define SHARC_PROPAGATION_DEPTH 3
#define SHARC_RESAMPLING_DEPTH_MIN 2
#define HASH_GRID_USE_NORMALS 1
#include "SHARC/SharcCommon.h"
#define STATIC_ASSERT(test) typedef uint mlConstantSizeCheck[(test)?1:-1]
#include "Libraries/NEE-AT/NEEATShared.hlsli"
#include "Rtxdi/DI/Reservoir.hlsli"
#include "Rtxdi/GI/ReSTIRGIParameters.h"
#define RTXDI_GI_RESERVOIR_BUFFER mlUnused
#define RTXDI_ENABLE_STORE_RESERVOIR 0
RWStructuredBuffer<RTXDI_PackedGIReservoir> mlUnused:register(u14);
#include "Rtxdi/GI/Reservoir.hlsli"

cbuffer Frame:register(b0){
    float4 mlClock; float3 eye; float mlDT;
    float4 mlSun,mlSky,control,tint,mlRays[3],mlSize,mlStep,mlParams[16];
};
cbuffer Scene:register(b1){
    uint mlStage,mlFrame,mlMode,mlReset,mlLights,mlCapacity,mlWidth,mlHeight;
};
float4 Param(int i){return mlParams[clamp(i,0,15)];}
struct Face{float4 a,b,c,shape;};
RaytracingAccelerationStructure mlWorld:register(t0);
StructuredBuffer<Face> mlFaces:register(t1);
RWTexture3D<float4> mlColor:register(u0),mlMotion:register(u1),mlNormal:register(u2),
    mlDiffuse:register(u3),mlSpecular:register(u4),mlRaw:register(u5);
RWStructuredBuffer<uint> mlStats:register(u6);
RWStructuredBuffer<uint64_t> mlHashes:register(u7);
RWStructuredBuffer<SharcAccumulationData> mlAccum:register(u8);
RWStructuredBuffer<SharcPackedData> mlResolved:register(u9);
RWTexture2D<float> mlFeedbackWeight:register(u10);
RWTexture2D<uint> mlFeedbackIndex:register(u11);
RWStructuredBuffer<float> mlDistribution:register(u12);
struct History {
    float3 pos;uint normal;
    float4 color;
    uint4 direct;
    RTXDI_PackedGIReservoir indirect;
};
RWStructuredBuffer<History> mlHistory:register(u13);
static const uint mlEntries=524288;
float mlLuma(float3 x){return dot(x,float3(.2126,.7152,.0722));}
float mlPeak(float3 x){return max(max(x.x,x.y),x.z);}
uint2 mlDims(){return uint2(mlWidth,mlHeight);}
uint2 mlFeedback(uint index){return uint2(index&2047,index>>11);}
uint3 mlCoord(uint index){return uint3(index&2047,(index>>11)&63,index>>17);}
uint mlTile(uint2 p){return (p.x/16+(p.y/16)*((mlWidth+15)/16))*32;}
struct Hit {
    float3 worldPos,normal,baseColor,emission,lamp,absorption;
    float hitDistance,metal,roughness,ior,curvature;
    float2 cone;
    int material,tag;
    bool inside,delicate;
};
Hit mlShade(float3 o,float3 d,float3 n,float dist,int mat,bool inside,int bounce,float2 cone,bool spec) {
    Hit hit=(Hit)0;
    hit.hitDistance=dist;hit.worldPos=o+d*dist;hit.normal=n;hit.material=mat;hit.tag=mat;
    hit.roughness=.7;hit.baseColor=.5;hit.inside=inside;hit.ior=1;hit.cone=cone;
    bool enhance=true;
    // MATERIAL
    hit.hitDistance=dist;hit.worldPos=o+d*dist;hit.normal=n;hit.inside=inside;
    hit.metal=saturate(hit.metal);hit.roughness=saturate(hit.roughness);
    hit.baseColor=saturate(hit.baseColor);hit.ior=clamp(hit.ior,1,4);
    hit.emission=clamp(hit.emission,0,100);hit.lamp=clamp(hit.lamp,0,100);
    return hit;
}
struct Light{float3 center,u,v,energy;};
Light mlEmitter(uint id) {
    Light source=(Light)0;
    // EMITTER
    source.energy=clamp(source.energy,0,1000);
    return source;
}
bool mlCast(float3 o,float3 d,float end,out float dist,out uint index) {
    RayDesc ray;
    ray.Origin=o;ray.Direction=d;ray.TMin=.0004;ray.TMax=max(.0005,end);
    RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES> q;
    q.TraceRayInline(mlWorld,RAY_FLAG_NONE,255,ray);
    q.Proceed();
    bool found=q.CommittedStatus()==COMMITTED_TRIANGLE_HIT;
    dist=found?q.CommittedRayT():65504;index=found?q.CommittedPrimitiveIndex():0;
    return found;
}
Hit mlTrace(float3 o,float3 d,int bounce,float2 cone,bool spec) {
    float dist;uint face;
    if(!mlCast(o,d,16384,dist,face)){Hit miss=(Hit)0;miss.hitDistance=-1;return miss;}
    Face f=mlFaces[face];
    float3 n=normalize(cross(f.b.xyz-f.a.xyz,f.c.xyz-f.a.xyz));
    float3 radial=o+d*dist-f.shape.xyz;
    if(f.shape.w>0)n=normalize(radial*float3(1,f.shape.w==1?1:0,1));
    bool inside=dot(n,d)>0;
    return mlShade(o,d,inside?-n:n,dist,int(f.a.w),inside,bounce,cone,spec);
}
float3 mlVisibility(float3 p,float3 n,float3 target){
    float3 v=target-p;float t=length(v);
    if(t<.004 || dot(n,v)<=0)return 0;
    float3 d=v/t;float dist;uint face;
    if(!mlCast(p+n*.001,d,t-.003,dist,face))return 1;
    Face f=mlFaces[face];
    if(f.shape.w!=1)return 0;
    float3 hitP=p+n*.001+d*dist;
    float3 axis=normalize(hitP-f.shape.xyz);
    Hit h=mlShade(p+n*.001,d,axis,dist,int(f.a.w),false,1,0,false);
    if(!any(h.absorption>0) && h.ior<=1)return 0;
    float chord=max(0,-2*dot(hitP-f.shape.xyz,d));
    if(mlCast(hitP+d*(chord+.003),d,t-dist-chord-.006,dist,face))return 0;
    return exp(-max(0,h.absorption)*chord)*.65;
}
SharcParameters mlSharc(){
    SharcParameters s;
    s.hashGridParameters.cameraPosition=eye;
    s.hashGridParameters.sceneScale=40;
    s.hashGridParameters.logarithmBase=SHARC_GRID_LOGARITHM_BASE;
    s.hashGridParameters.levelBias=SHARC_GRID_LEVEL_BIAS;
    s.hashGridData.capacity=mlEntries;
    s.hashGridData.hashEntriesBuffer=mlHashes;
    s.radianceScale=1000;
    s.accumulationBuffer=mlAccum;
    s.resolvedBuffer=mlResolved;
    return s;
}
SharcHitData mlCacheHit(Hit h){
    SharcHitData data=(SharcHitData)0;
    data.positionWorld=h.worldPos;
    data.normalWorld=h.normal;
    data.materialDemodulation=max(.04,h.baseColor);
    data.emissive=h.emission+h.lamp;
    return data;
}

// NEE-AT. Bake previous per-pixel feedback into tile probabilities and mix
// with the global emitter power distribution so every emitter stays reachable.
groupshared uint mlBin[32];
groupshared float mlPower[32];
void mlBake(uint2 block,uint tid){
    if(tid<32) {
        mlBin[tid]=0;mlPower[tid]=0;
        if(tid<mlLights){
            Light l=mlEmitter(tid);
            mlPower[tid]=max(1e-4,mlLuma(l.energy)*length(cross(l.u,l.v)));
        }
    }
    GroupMemoryBarrierWithGroupSync();
    if(!mlReset){
        for(uint j=tid;j<256;j+=64){
            uint2 px=block*16+uint2(j%16,j/16);
            if(all(px<mlDims())){
                NEEAT::FeedbackReservoir r=NEEAT::FeedbackReservoir::make(mlFeedback(px.x+px.y*mlWidth),mlFeedbackWeight,mlFeedbackIndex);
                uint id;bool direct;
                r.GetCandidate(id,direct);
                if(id<mlLights) InterlockedAdd(mlBin[id],uint(1+min(500,r.GetTotalWeight()*200)));
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();
    if(tid<mlLights){
        float total=0;uint local=0;
        for(uint i=0;i<mlLights;i++){total+=mlPower[i];local+=mlBin[i];}
        float base=mlPower[tid]/max(.0001,total);
        float p=lerp(base,mlBin[tid]/float(max(1u,local)),local>0?.55:0);
        uint slot=mlTile(block*16)+tid;
        mlDistribution[slot]=mlReset?p:lerp(mlDistribution[slot],p,.4);
    }
}
uint mlChoose(uint tile,float u,out float pdf){
    uint i=0;
    for(;i+1<mlLights;i++){
        float p=mlDistribution[tile+i];
        if(u<p)break;
        u-=p;
    }
    pdf=max(.00001,mlDistribution[tile+i]);
    return i;
}
float3 mlLightAt(Hit hit,uint id,float2 uv,out float3 pos){
    Light l=mlEmitter(id);
    pos=l.center+(uv.x-.5)*l.u+(uv.y-.5)*l.v;
    float3 to=pos-hit.worldPos;
    float d2=max(1e-6,dot(to,to));
    float3 L=to*rsqrt(d2);
    return l.energy*max(0,dot(cross(l.u,l.v),-L))*saturate(dot(hit.normal,L))*K_1_PI/d2;
}
float3 mlDirect(Hit h,uint tile,inout RNGState rng,inout NEEAT::FeedbackReservoir feedback,bool train) {
    float pdf;uint id=mlChoose(tile,rng.getNextUniformRand(),pdf);
    float3 pos;
    float3 incident=mlLightAt(h,id,rng.getNextUniformRand2(),pos)/pdf;
    if(!any(incident>0))return 0;
    float3 result=h.baseColor*(1-h.metal)*incident*mlVisibility(h.worldPos,h.normal,pos);
    if(!train && mlLuma(result)>0)feedback.Add(rng.getNextUniformRand(),id,mlLuma(result),true);
    return FireflyClamp(result,12);
}
bool mlGlass(Hit h){return h.ior>1 || any(h.absorption>0);}
float3 mlRefraction(Hit h,float3 d,inout RNGState rng,out float3 next) {
    float eta=h.inside?h.ior:1/h.ior;
    float3 trans=refract(d,h.normal,eta);
    float f0=square((h.ior-1)/(h.ior+1));
    float f=h.ior<=1?0:Schlick_Fresnel(f0.xxx,saturate(-dot(d,h.normal))).x;
    next=dot(trans,trans)<.5 || rng.getNextUniformRand()<f?reflect(d,h.normal):normalize(trans);
    return h.inside?exp(-max(0,h.absorption)*h.hitDistance):1;
}
// The primary lobe is selected explicitly. Later vertices sample NVIDIA's
// GGX VNDF / cosine mixture. Account for the selection PDF exactly once.
float3 mlScatter(Hit h,float3 d,inout RNGState rng,int choice,out float3 next,out bool spec) {
    spec=true;
    if(mlGlass(h))return mlRefraction(h,d,rng,next);
    float3 viewDir=-d,normal=h.normal;
    float3 micro=SampleVNDF(rng.getNextUniformRand2(),viewDir,normal,square(h.roughness));
    float3 F=Schlick_Fresnel(lerp(.04,h.baseColor,h.metal),saturate(dot(viewDir,micro)));
    float p=choice<0?lerp(.2,1,h.metal):float(choice);
    if(rng.getNextUniformRand()<p) {
        next=reflect(d,micro);
        return F*SmithGGX_G2_over_G1v(max(.0001,h.roughness),saturate(dot(viewDir,normal)),saturate(dot(next,normal)))/p;
    }
    spec=false;
    next=normalize(normal+.995*sample_sphere(rng.getNextUniformRand2()));
    return h.baseColor*(1-h.metal)*(1-F)/max(.00001,1-p);
}
bool mlTerminate(float3 throughput,uint vertex,uint limit,inout RNGState rng,out float correction) {
    correction=1;
    if(mlPeak(throughput)<.00001)return true;
    if(vertex<3)return false;
// RTXPT 189-200
    if(rng.getNextUniformRand()<prob)return true;
    correction=1/max(.001,1-prob);
    return false;
}
float3 mlOffset(Hit h,float3 next){
    return h.worldPos+h.normal*(dot(next,h.normal)<0?-.0015:.0015);
}
void mlTrain(uint2 px,uint sampleIndex) {
    RNGState rng;rng.initRngSeed(px,sampleIndex);
    uint tile=mlTile(px);
    float2 film=2*(px+rng.getNextUniformRand2())/float2(mlDims())-1;
    float3 d=normalize(Param(0).xyz+film.x*Param(1).xyz-film.y*Param(2).xyz),o=eye;
    SharcParameters cache=mlSharc();
    SharcState state=(SharcState)0;
    SharcInit(state);
    NEEAT::FeedbackReservoir unused=NEEAT::FeedbackReservoir::make(0,mlFeedbackWeight,mlFeedbackIndex);
    bool spec=true;
    [loop]for(int i=0;i<6;i++) {
        Hit h=mlTrace(o,d,i,0,spec);
        if(h.hitDistance<0){SharcUpdateMiss(cache,state,0);break;}
        if(mlGlass(h) || h.metal>.8){SharcUpdateMiss(cache,state,h.emission+h.lamp);break;}
        float3 direct=mlDirect(h,tile,rng,unused,true);
        if(!SharcUpdateHit(cache,state,mlCacheHit(h),direct,rng.getNextUniformRand()))break;
        float3 next;
        float3 thp=mlScatter(h,d,rng,0,next,spec);
        SharcSetThroughput(state,thp);
        o=mlOffset(h,next);d=next;
    }
}
// Path continuation after the primary surface, with SHaRC on eligible
// secondary diffuse hits only. Directly visible detail stays full resolution.
float3 mlPath(Hit primary,float3 direction,int choice,uint depth,uint tile,bool useCache,
              inout RNGState rng,inout NEEAT::FeedbackReservoir feedback,out Hit secondary,out float3 factor,out bool used) {
    secondary=(Hit)0;secondary.hitDistance=-1;used=false;
    float3 d;bool spec;
    factor=mlScatter(primary,direction,rng,choice,d,spec);
    if(mlPeak(factor)<.00001)return 0;
    float3 o=mlOffset(primary,d);
    float3 radiance=0,throughput=1;
    float2 cone=primary.cone;
    if(spec)cone.y+=2*primary.curvature;
    [loop]for(uint i=1;i<depth;i++){
        Hit h=mlTrace(o,d,i,cone,spec);
        if(h.hitDistance<0)break;
        if(i==1)secondary=h;
        bool glass=mlGlass(h);
        if(useCache && !spec && !glass && h.metal<.35 && !any(h.lamp>0)){
            SharcParameters s=mlSharc();
            float extent=HashGridGetVoxelSize(HashGridGetLevel(h.worldPos,s.hashGridParameters),s.hashGridParameters);
            float3 light;
            if(h.hitDistance>1.5*extent && SharcGetCachedRadiance(s,mlCacheHit(h),light,true)){
                radiance+=FireflyClamp(throughput*light,12);
                used=true;break;
            }
        }
        float3 signal=h.emission+(spec?h.lamp:0);
        if(!glass && h.metal<1)signal+=mlDirect(h,tile,rng,feedback,false);
        radiance+=FireflyClamp(throughput*signal,12);
        if(i+1==depth)break;
        float3 next;
        throughput*=mlScatter(h,d,rng,-1,next,spec);
        float correction;
        if(mlTerminate(throughput,i,depth,rng,correction))break;
        throughput*=correction;
        o=mlOffset(h,next);d=next;
        cone=spec?float2(h.cone.x,h.cone.y+2*h.curvature):0;
    }
    return radiance;
}

float3 mlGI(Hit h,RTXDI_GIReservoir r){
    float3 v=r.position-h.worldPos;
    return r.radiance*(saturate(dot(v,h.normal)*rsqrt(max(1e-6,dot(v,v))))*K_1_PI);
}
float mlJacobian(float3 newer,float3 older,RTXDI_GIReservoir gi){
    float3 a=newer-gi.position,b=older-gi.position;
    float aa=max(1e-5,dot(a,a)),bb=max(1e-5,dot(b,b));
    float c=max(0,dot(gi.normal,a)*rsqrt(aa)),p=max(0,dot(gi.normal,b)*rsqrt(bb));
    float jacobian=c*bb/max(1e-6,p*aa);
    return jacobian<.33 || jacobian>3?0:jacobian;
}
// RTXDI reserves the upper 16 bits for application-specific history rejection.
uint mlSurfaceKey(Hit h) {
    return ((uint(h.tag)&0x7fff) | (any(h.lamp>0) ? 0x8000 : 0))<<16;
}
bool mlCompatible(Hit h,History src){
    return src.color.w>0 && (src.indirect.packed_miscData_age_M&0xffff0000)==mlSurfaceKey(h);
}
float3 mlReuse(Hit h,uint tile,float2 prevPixel,uint prevBase,inout RNGState rng,
    inout NEEAT::FeedbackReservoir feedback,inout History dst,float3 firstBounce,Hit second,
    float3 diffuse,bool giEnabled) {
    // ReSTIR DI initial samples drawn from the adaptive tile distribution.
    RTXDI_DIReservoir di=RTXDI_EmptyDIReservoir();
    float3 pos;
    for(uint i=0;i<4;i++){
        float pdf;uint id=mlChoose(tile,rng.getNextUniformRand(),pdf);
        float2 uv=rng.getNextUniformRand2();
        float3 c=mlLightAt(h,id,uv,pos);
        RTXDI_StreamSample(di,id,uv,rng.getNextUniformRand(),mlLuma(c),1/pdf);
    }
    RTXDI_FinalizeResampling(di,1,max(1,di.M));
    di.M=1;
    RTXDI_GIReservoir gi=RTXDI_EmptyGIReservoir();
    bool valid=second.hitDistance>0 && !mlGlass(second) && second.metal<.5;
    if(giEnabled && valid){
        float pdf=saturate(dot(normalize(second.worldPos-h.worldPos),h.normal))*K_1_PI;
        RTXDI_GIReservoir sampleGI=RTXDI_MakeGIReservoir(second.worldPos,second.normal,firstBounce,max(.0001,pdf));
        RTXDI_CombineGIReservoirs(gi,sampleGI,rng.getNextUniformRand(),mlLuma(mlGI(h,sampleGI)));
    }
    RTXDI_DIReservoir mixed=RTXDI_EmptyDIReservoir();
    RTXDI_CombineDIReservoirs(mixed,di,rng.getNextUniformRand(),di.targetPdf);
    // One reprojected and two spatial samples from the immutable last frame.
    [loop]for(uint k=0;k<3 && !mlReset;k++){
        int2 p=int2(floor(prevPixel));
        if(k!=0)p+=int2(round(5*SampleDiskUniform(rng.getNextUniformRand2())));
        if(any(p<0) || any(p>=int2(mlDims())))continue;
        History src=mlHistory[prevBase+p.x+p.y*mlWidth];
        if(!mlCompatible(h,src) || length(src.pos-h.worldPos)>.02+h.hitDistance*.045 ||
           dot(RTXDI_DecodeNormalizedVectorFromSnorm2x16(src.normal),h.normal)<.97)continue;
        RTXDI_DIReservoir old=RTXDI_EmptyDIReservoir();
        old.lightData=src.direct.x;old.uvData=src.direct.y;
        old.weightSum=asfloat(src.direct.z);old.M=min(8u,src.direct.w);
        if(RTXDI_IsValidDIReservoir(old) && RTXDI_GetDIReservoirLightIndex(old)<mlLights){
            float3 c=mlLightAt(h,RTXDI_GetDIReservoirLightIndex(old),RTXDI_GetDIReservoirSampleUV(old),pos);
            RTXDI_CombineDIReservoirs(mixed,old,rng.getNextUniformRand(),mlLuma(c));
        }
        if(giEnabled && valid){
            RTXDI_GIReservoir g=RTXDI_UnpackGIReservoir(src.indirect);
            if(RTXDI_IsValidGIReservoir(g) && g.age<12){
                g.M=min(5u,g.M);g.age++;
                float jac=mlJacobian(h.worldPos,src.pos,g);
                if(jac>0){
                    g.weightSum*=jac;
                    RTXDI_CombineGIReservoirs(gi,g,rng.getNextUniformRand(),mlLuma(mlGI(h,g)));
                }
            }
        }
    }
    RTXDI_FinalizeResampling(mixed,1,max(1,mixed.M));
    dst.direct=uint4(mixed.lightData,mixed.uvData,asuint(mixed.weightSum),uint(mixed.M));
    float3 result=0;
    if(RTXDI_IsValidDIReservoir(mixed)){
        uint index=RTXDI_GetDIReservoirLightIndex(mixed);
        float3 light=mlLightAt(h,index,RTXDI_GetDIReservoirSampleUV(mixed),pos);
        result=light*h.baseColor*(1-h.metal)*mixed.weightSum*mlVisibility(h.worldPos,h.normal,pos);
        if(mlLuma(result)>0)feedback.Add(rng.getNextUniformRand(),index,mlLuma(result),true);
    }
    if(giEnabled){
        float3 indirect=firstBounce;
        if(valid && RTXDI_IsValidGIReservoir(gi)){
            RTXDI_FinalizeGIResampling(gi,1,max(1u,gi.M)*mlLuma(mlGI(h,gi)));
            dst.indirect=RTXDI_PackGIReservoir(gi,0);
            indirect=mlGI(h,gi)*gi.weightSum;
            if(gi.age>0)indirect*=mlVisibility(h.worldPos,h.normal,gi.position);
        }
        result+=indirect*diffuse;
    }
    return FireflyClamp(result,12);
}
void mlRender(uint2 px){
    uint index=px.y*mlWidth+px.x;
    uint base=(mlFrame&1)*mlCapacity,previous=mlCapacity-base;
    uint3 cell=mlCoord(index);
    uint tile=mlTile(px);
    bool rr=mlMode==2;
    bool cache=Param(15).x>.5;
    uint depth=uint(clamp(control.x,1,65));
    uint spp=uint(clamp(Param(15).w,1,16));
    RNGState rng;rng.initRngSeed(px,mlFrame);
    float2 jitter=mlMode>0?Param(4).zw:0;
    float2 film=2*(px+.5+jitter)/float2(mlDims())-1;
    float3 d=normalize(Param(0).xyz+Param(1).xyz*film.x-Param(2).xyz*film.y);
    float2 cone=float2(0,2*length(Param(2).xyz)*max(.35,dot(d,Param(0).xyz))/float(mlHeight));
    Hit h=mlTrace(eye,d,0,cone,true);
    NEEAT::FeedbackReservoir feedback=NEEAT::FeedbackReservoir::make(mlFeedback(index),mlFeedbackWeight,mlFeedbackIndex);
    feedback.Clear();
    if(index==0){
        mlStats[1]=uint(tint.x);mlStats[5]=uint(Param(15).z);
        mlStats[60]=1;mlStats[61]=cache?1:0;mlStats[62]=mlMode;
    }
    if(h.hitDistance<0){
        mlHistory[base+index]=(History)0;
        mlColor[cell]=float4(0,0,0,65504);mlNormal[cell]=float4(0,0,1,1);
        mlMotion[cell]=0;mlDiffuse[cell]=0;mlSpecular[cell]=0;mlRaw[cell]=0;
        return;
    }
    bool glass=mlGlass(h);
    float3 prior=h.worldPos-Param(11).xyz;
    float priorZ=dot(prior,Param(12).xyz);
    float2 prev=(.5+.5*float2(dot(prior,Param(13).xyz),dot(prior,Param(14).xyz))/max(.001,priorZ))*float2(mlDims());
    float2 velocity=priorZ>.001?clamp(prev-px-.5-jitter,-32000,32000):0;
    prev-=float2(Param(11).w,Param(12).w);
    History dst=(History)0;
    dst.pos=h.worldPos;dst.normal=RTXDI_EncodeNormalizedVectorToSnorm2x16(h.normal);
    float3 sum=0,singlePath=0;
    bool canDiffuse=!glass && h.metal<1;
    uint cacheHits=0;
    [loop]for(uint i=0;i<spp;i++){
        float3 value=h.emission+h.lamp;
        Hit secondary=(Hit)0;float3 diffuse=0,bounced=0;bool used=false;
        if(depth>1 && canDiffuse){
            bounced=mlPath(h,d,0,depth,tile,cache,rng,feedback,secondary,diffuse,used);
            cacheHits+=used?1:0;
        }
        if(canDiffuse){
            if(!rr && i==0)value+=mlReuse(h,tile,prev,previous,rng,feedback,dst,bounced,secondary,diffuse,depth>1);
            else value+=mlDirect(h,tile,rng,feedback,false)+bounced*diffuse;
        }
        if(depth>1){
            float3 factor;
            float3 spec=mlPath(h,d,1,depth,tile,cache,rng,feedback,secondary,factor,used);
            value+=spec*factor;
            cacheHits+=used?1:0;
        }
        if(!all(isfinite(value))) value=0;
        value=clamp(value,0,8);
        if(i==0)singlePath=value;
        sum+=value;
    }
    float3 color=sum/spp;
    float samples=spp;
    dst.indirect.packed_miscData_age_M|=mlSurfaceKey(h);
    if(!rr && tint.w!=1 && !mlReset && priorZ>0 && (mlMode==0 || tint.z>.5)){
        // Rounding a Halton offset at every frame can advect lighting across
        // a stationary surface. Reproject continuously and reject other materials.
        float motion=length(velocity);
        float2 coord=mlMode==0 && motion<.001?float2(px):prev-.5;
        int2 top=int2(floor(coord));
        float2 f=frac(coord);
        float4 oldColor=0;
        float weight=0;
        [unroll]for(uint t=0;t<4;t++){
            int2 delta=int2(t&1,t>>1);
            int2 p=top+delta;
            float2 w=lerp(1-f,f,float2(delta));
            float k=w.x*w.y;
            if(k<.00001 || any(p<0) || any(p>=int2(mlDims())))continue;
            History old=mlHistory[previous+uint(p.y)*mlWidth+uint(p.x)];
            if(!mlCompatible(h,old) || length(old.pos-h.worldPos)>.005+h.hitDistance*.018 ||
               dot(RTXDI_DecodeNormalizedVectorFromSnorm2x16(old.normal),h.normal)<.995)continue;
            oldColor+=old.color*k;weight+=k;
        }
        if(weight>.2){
            oldColor/=weight;
            float keep=min(oldColor.w,mlMode==0?1024-spp:6*spp);
            if(motion>.05)keep=min(keep,(glass || h.metal>.4?.5:h.roughness<.25?2:12)*spp);
            if(motion>.05 || mlMode!=0){
                if(h.delicate || any(h.lamp>0) || any(h.emission>0))keep=0;
                else if(!glass && h.roughness>.4){
                    // Limit rare high-energy paths during reprojection. Leave stable
                    // native progressive samples and all raw paths unchanged.
                    float peak=mlLuma(color),expected=mlLuma(oldColor.rgb);
                    color*=min(1,(.35+4*expected)/max(.0001,peak));
                }
            }
            keep*=saturate(weight*1.25);
            color=lerp(color,oldColor.rgb,keep/(keep+spp));samples+=keep;
        }
    }
    dst.color=float4(color,samples);
    mlHistory[base+index]=dst;
    float reflection=65504;
    if(rr){
        uint id;float3 refl=reflect(d,h.normal);
        mlCast(h.worldPos+refl*.0015,refl,65504,reflection,id);
    }
    float3 f0=glass?square((h.ior-1)/(h.ior+1)).xxx:lerp(.04,h.baseColor,h.metal);
    mlColor[cell]=float4(color,max(.0001,dot(h.worldPos-eye,Param(0).xyz)));
    mlMotion[cell]=float4(velocity,reflection,0);
    mlNormal[cell]=float4(h.normal,square(h.roughness));
    mlDiffuse[cell]=float4(glass?0:h.baseColor*(1-h.metal),0);
    mlSpecular[cell]=float4(Schlick_Fresnel(f0,saturate(-dot(h.normal,d))),0);
    mlRaw[cell]=float4(singlePath,h.tag);
    if(index%127==0){
        InterlockedAdd(mlStats[2],1);InterlockedAdd(mlStats[3],cacheHits>0?1:0);
        InterlockedAdd(mlStats[4],cacheHits);InterlockedAdd(mlStats[6],1);
        if(!rr && canDiffuse){
            InterlockedAdd(mlStats[59],1);
            if(dst.direct.x!=0)InterlockedAdd(mlStats[56],1);
            if((dst.indirect.packed_miscData_age_M&255)!=0)InterlockedAdd(mlStats[57],1);
        }
    }
    if(index==0)mlStats[0]=uint(samples);
}
[numthreads(8,8,1)]
void main(uint3 id:SV_DispatchThreadID,uint3 group:SV_GroupID,uint tid:SV_GroupIndex){
    uint entry=group.x*64+tid;
    if(mlStage==0){
        if(entry<64)mlStats[entry]=0;
        if(mlReset && entry<mlEntries){
            mlHashes[entry]=0;mlAccum[entry]=(SharcAccumulationData)0;mlResolved[entry]=(SharcPackedData)0;
        }
    }else if(mlStage==1){
        mlBake(group.xy,tid);
        if(!any(id))mlStats[58]=mlLights;
    }else if(mlStage==2){
        uint2 p=id.xy*4+uint2(mlFrame%4,(mlFrame/4)%4);
        if(all(p<mlDims()))mlTrain(p,mlFrame+781);
    }else if(mlStage==3){
        SharcResolveParameters params=(SharcResolveParameters)0;
        params.accumulationFrameNum=24;
        params.staleFrameNumMax=48;
        params.cameraPositionPrev=Param(11).xyz;
        if(entry<mlEntries)SharcResolveEntry(entry,mlSharc(),params);
    }else if(mlStage==4 && all(id.xy<mlDims()))mlRender(id.xy);
}
