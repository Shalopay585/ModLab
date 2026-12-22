// Native bindings for NVIDIA RTXPT 1.9 IntroSample. Get-RTXPT.ps1
// composes the pinned integrator and Donut functions at build time.
RaytracingAccelerationStructure world : register(t0);
StructuredBuffer<float4> faces : register(t1);
RWTexture2D<float4> outputColor : register(u0);
cbuffer Camera : register(b0) {
    float4 clock, eye, sun, energy, control, tint, corner, horizontal, vertical;
    uint width,height,bounces,sampleIndex;
}
static const float K_PI=3.14159265359, M_PI=K_PI, K_2PI=2*K_PI, K_1_PI=1/K_PI;
float square(float a){return a*a;}
struct Ray {float3 origin,dir;};
struct PayloadLite {
    float3 baseColor,normal,worldPos,motionVector;
    float metal,roughness,hitDistance,opacity,diffTx,ao;
    uint shaderId;
};
static const uint ShaderIdStandardGGX=0,ShaderIdEmissive=1,ShaderIdGlassGGX=2;
uint Hash32(uint x);
float Hash32ToFloat(uint x);
namespace Bridge {
Ray computeCameraRay(uint2 pixel) {
    uint seed=Hash32(pixel.x+width*pixel.y)^Hash32(sampleIndex);
    float2 shift=float2(Hash32ToFloat(Hash32(seed)),Hash32ToFloat(Hash32(seed+1u)));
    float2 uv=(float2(pixel)+shift)/float2(width,height);
    Ray ray;
    ray.origin=eye.xyz;
    ray.dir=normalize(corner.xyz+horizontal.xyz*uv.x+vertical.xyz*uv.y);
    return ray;
}
}
float3 Environment(float3 d) {
    return vertical.w*lerp(float3(.63,.73,.84),float3(.09,.24,.64),sqrt(saturate(d.y)));
}
bool TraceVisibilityRay(float3 origin,float3 direction,float distance) {
    RayDesc ray;
    ray.Origin=origin;ray.Direction=direction;ray.TMin=.001;ray.TMax=distance;
    RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> shadow;
    shadow.TraceRayInline(world,RAY_FLAG_NONE,255,ray);
    while(shadow.Proceed()){}
    return shadow.CommittedStatus()==COMMITTED_NOTHING;
}
PayloadLite TraceSurface(RayDesc ray) {
    RayQuery<RAY_FLAG_FORCE_OPAQUE> query;
    query.TraceRayInline(world,RAY_FLAG_NONE,255,ray);
    while(query.Proceed()){}
    PayloadLite p=(PayloadLite)0;
    p.hitDistance=-1;
    if(query.CommittedStatus()==COMMITTED_TRIANGLE_HIT){
        uint index=query.CommittedPrimitiveIndex()*2;
        p.hitDistance=query.CommittedRayT();
        p.worldPos=ray.Origin+ray.Direction*p.hitDistance;
        float3 n=faces[index].xyz;
        p.normal=dot(n,ray.Direction)>0?-n:n;
        float3 color=max(faces[index+1].xyz,0);
        p.shaderId=any(color>1)?ShaderIdEmissive:ShaderIdStandardGGX;
        p.baseColor=p.shaderId==ShaderIdEmissive?color:saturate(color);
        p.roughness=corner.w;
        p.metal=horizontal.w;
        p.ao=p.opacity=1;
    }
    return p;
}
#include "RTXPT_Intro.hlsli"
[numthreads(8,8,1)]
void main(uint3 pos:SV_DispatchThreadID) {
    if(pos.x>=width || pos.y>=height)return;
    float3 sampleColor=IntegrateRTXPT(pos.xy);
    if(!all(isfinite(sampleColor)))sampleColor=0;
    float3 previous=sampleIndex?outputColor[pos.xy].xyz:0;
    outputColor[pos.xy]=float4(lerp(previous,clamp(sampleColor,0,64),1./min(sampleIndex+1,128u)),1);
}
