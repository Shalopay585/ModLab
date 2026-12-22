// Same scene snapshot as Trace. Ray queries execute on the adapter's DXR 1.1 queue.
RaytracingAccelerationStructure world : register(t0);
StructuredBuffer<float4> faces : register(t1);
RWTexture2D<float4> radiance : register(u0);
cbuffer Camera:register(b0) {
    float4 clock, eye, sun, energy, control, tint, corner, horizontal, vertical;
    uint width,height,bounces,sampleIndex;
}
uint scramble(uint n) {
    n ^= n >> 16; n *= 0x7feb352du; n ^= n >> 15; n *= 0x846ca68bu;
    return n ^ (n >> 16);
}
float rnd(inout uint state){state=scramble(state+13); return (state>>8)/16777216.;}
float3 sampleSky(float3 d) {
    return lerp(float3(.63,.73,.84),float3(.09,.24,.64),sqrt(saturate(d.y)));
}
[numthreads(8,8,1)]
void main(uint3 pos:SV_DispatchThreadID) {
    if(pos.x>=width||pos.y>=height)return;
    uint seed=scramble(pos.x+width*pos.y)^scramble(sampleIndex);
    float2 uv=(float2(pos.xy)+float2(rnd(seed),rnd(seed)))/float2(width,height);
    RayDesc r; r.Origin=eye.xyz; r.Direction=normalize(corner.xyz+horizontal.xyz*uv.x+vertical.xyz*uv.y);
    r.TMin=.002; r.TMax=3000;
    float3 throughput=1,result=0;
    for(uint bounce=0;bounce<bounces;bounce++){
        RayQuery<RAY_FLAG_FORCE_OPAQUE> query;
        query.TraceRayInline(world,RAY_FLAG_NONE,255,r);
        while(query.Proceed()){}
        if(query.CommittedStatus()!=COMMITTED_TRIANGLE_HIT){result+=throughput*sampleSky(r.Direction);break;}
        uint i=query.CommittedPrimitiveIndex()*2;
        float3 n=faces[i].xyz;
        if(dot(n,r.Direction)>0)n=-n;
        float3 material=max(0,faces[i+1].xyz);
        float3 base=saturate(material);
        float3 p=r.Origin+query.CommittedRayT()*r.Direction+n*.003;
        result+=throughput*max(material-1,0);
        float cosine=dot(n,sun.xyz);
        if(cosine>0){
            RayDesc light; light.Origin=p;light.Direction=sun.xyz;light.TMin=.002;light.TMax=2000;
            RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> shadow;
            shadow.TraceRayInline(world,RAY_FLAG_NONE,255,light);
            while(shadow.Proceed()){}
            if(shadow.CommittedStatus()==COMMITTED_NOTHING)result+=throughput*base*energy.xyz*(cosine*.31830989);
        }
        float z=rnd(seed)*2-1,phi=rnd(seed)*6.2831853;
        float3 hemisphere=normalize(n+float3(sqrt(saturate(1-z*z))*float2(cos(phi),sin(phi)),z));
        float specular=saturate(control.w);
        r.Direction=rnd(seed)<specular?reflect(r.Direction,n):hemisphere;
        r.Origin=p;
        throughput*=base;
    }
    float3 previous=sampleIndex?radiance[pos.xy].xyz:0;
    radiance[pos.xy]=float4(lerp(previous,min(result,64),1./min(sampleIndex+1,128u)),1);
}
