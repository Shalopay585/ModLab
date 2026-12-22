// Procedural bridge for NVIDIA RTXPT v1.9 IntroSample. The numbered
// ranges come from the verified Get-RTXPT.ps1 library. See its licenses.
static const float K_PI=3.14159265359, M_PI=K_PI, K_2PI=2*K_PI, K_1_PI=1/K_PI;
float square(float a){return a*a;}
// NVIDIA 1-219
struct RtxHit {
    float3 worldPos,normal,baseColor,emission,lamp,absorption;
    float hitDistance,metal,roughness,ior,curvature;
    float2 cone;
    int material,tag;
    bool inside,delicate;
};
RtxHit RtxSurface(float3 o,float3 d,int bounce,float2 cone,bool spec,bool enhance) {
    RtxHit hit=(RtxHit)0;
    hit.hitDistance=-1;
    hit.roughness=1;
    hit.ior=1;
    // SURFACE
    hit.baseColor=saturate(hit.baseColor);
    hit.roughness=saturate(hit.roughness);
    hit.metal=saturate(hit.metal);
    hit.ior=clamp(hit.ior,1,4);
    return hit;
}
PathContextLite InitEmptyPath(uint2 pixelPos,uint sampleIndex,float3 origin,float3 direction)
// NVIDIA 222-229
    pathContext.rayDirection=direction;
    pathContext.rayOrigin=origin;
// NVIDIA 234-263
    float2 lightUV=pathContext.rng.getNextUniformRand2()-.5;
    float3 L=normal, radiance=0;
    float solidAngle=0;
    // LIGHT
    // Only the diffuse lobe samples the area emitter explicitly. GGX and
    // dielectric paths see it by continuation, so never count it twice.
    return diffuse*radiance*saturate(dot(normal,L))*max(0,solidAngle);
}
float3 RtxIntegrate(uint2 pixelPos,uint sampleIndex,float3 origin,float3 direction,
    RtxHit first,int depth,bool enhance,bool reuse,out float3 indirect,out float secondary,out float reflectedId) {
    indirect=0;secondary=0;reflectedId=0;
    float3 total=0;
    float NumBounces=clamp(depth,1,65)-1;
    bool glass=first.ior>1 || any(first.absorption>0);
    // Split the near glass interfaces and significant mixed lobes. The
    // remaining events use the upstream stochastic continuation estimator.
    int lanes=enhance && NumBounces>0 ? (glass ? min(3,depth) : (first.metal<1 ? 2 : 1)) : 1;
    [loop] for(int lane=0;lane<lanes;lane++) {
        PathContextLite pathContext=InitEmptyPath(pixelPos,sampleIndex*3u+uint(lane),origin,direction);
        float2 cone=0;
        float3 direct=0;
        bool spec=true;
// NVIDIA 287-289
            RtxHit payload=first;
            if(bounceNdx>0)
                payload=RtxSurface(pathContext.rayOrigin,pathContext.rayDirection,int(bounceNdx),cone,spec,enhance);
            if(payload.hitDistance<0) break;
            if(lane==0 && bounceNdx==(glass?2:1)) secondary=payload.tag;
            if(lane==1 && bounceNdx==1) reflectedId=payload.tag;
            bool split=bounceNdx==0 && lanes>1;
            if(!split || lane==0) {
                float3 emitted=payload.emission;
                if(!pathContext.prevBounceNeeCovered) emitted+=payload.lamp;
                pathContext.accumRadiance+=FireflyClamp(pathContext.throughput*emitted,16);
            }
            if(bounceNdx==0) direct=pathContext.accumRadiance;
// NVIDIA 332-335
            cone=payload.cone;
            if(payload.ior>1 || any(payload.absorption>0)) {
                float eta=payload.inside ? payload.ior : 1/payload.ior;
                if(payload.inside) pathContext.throughput*=exp(-max(0,payload.absorption)*payload.hitDistance);
                float3 t=refract(pathContext.rayDirection,normal,eta);
                float f0=square((payload.ior-1)/(payload.ior+1));
                float f=dot(t,t)<.5?1:payload.ior<=1?0:Schlick_Fresnel(f0.xxx,saturate(-dot(normal,pathContext.rayDirection))).x;
                bool internalSplit=glass && lanes==3 && bounceNdx==1 && lane!=1 && payload.inside;
                bool mirror=split ? lane==1 : internalSplit ? lane==2 : pathContext.rng.getNextUniformRand()<f;
                if(split || internalSplit) pathContext.throughput*=mirror?f:1-f;
                if(pathContext.throughput.x+pathContext.throughput.y+pathContext.throughput.z<.000001) break;
                cone.y=mirror?cone.y+2*payload.curvature:eta*cone.y+(eta-1)*payload.curvature;
                pathContext.rayDirection=mirror?reflect(pathContext.rayDirection,normal):normalize(t);
                pathContext.rayOrigin=payload.worldPos+.0015*pathContext.rayDirection;
                pathContext.prevBounceNeeCovered=false;
                spec=true;
                continue;
            }
            if(!split || lane==0)
// NVIDIA 338-345
            if(bounceNdx==0) {
                direct=pathContext.accumRadiance;
                if(reuse && lane==0) break;
            }
            if(bounceNdx>=NumBounces) break;
// NVIDIA 347-356
            float3 F0=lerp(.04,payload.baseColor,payload.metal);
// NVIDIA 358-370
            if(split) {rnd=lane==1?0:1;specMISProbability=lane==1?1:0;}
// NVIDIA 371-383
            else {
// NVIDIA 403-403
                pathContext.prevBounceNeeCovered=true;
// NVIDIA 422-423
            spec=!pathContext.prevBounceNeeCovered;
            if(spec) cone.y+=2*payload.curvature;
            else cone=0;
            pathContext.rayOrigin=payload.worldPos+.001*normal;
            float peak=max(pathContext.throughput.x,max(pathContext.throughput.y,pathContext.throughput.z));
            if(peak<.000001) break;
            if(bounceNdx>=4 && peak<.2) {
                float keep=max(.08,peak/.2);
                if(pathContext.rng.getNextUniformRand()>=keep) break;
                pathContext.throughput/=keep;
            }
        }
        if(lane==0) indirect=max(0,pathContext.accumRadiance-direct);
        total+=pathContext.accumRadiance;
    }
    if(all(pixelPos==0)) ReportMax(60,1);
    return total;
}
