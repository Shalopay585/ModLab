// Flatten the final extended field into private, single-sample NGX inputs.
// The shader and all UAVs are fixed by the game, never the mod.
Texture3D<float4> radiance : register(t0);
Texture3D<float4> motionHit : register(t1);
Texture3D<float4> normalRoughness : register(t2);
Texture3D<float4> diffuse : register(t3);
Texture3D<float4> specular : register(t4);
RWTexture2D<float4> outColor : register(u0);
RWTexture2D<float> outDepth : register(u1);
RWTexture2D<float2> outMotion : register(u2);
RWTexture2D<float4> outNormal : register(u3);
RWTexture2D<float4> outDiffuse : register(u4);
RWTexture2D<float4> outSpecular : register(u5);
RWTexture2D<float> outHit : register(u6);
cbuffer Projection : register(b0) { float2 depthMap; uint mode; uint reserved; };
[numthreads(8,8,1)]
void main(uint3 id:SV_DispatchThreadID) {
    uint w,h;
    outColor.GetDimensions(w,h);
    if(id.x>=w || id.y>=h) return;
    uint3 size;
    radiance.GetDimensions(size.x,size.y,size.z);
    uint index=id.y*w+id.x;
    uint3 p=uint3(index%size.x,(index/size.x)%size.y,index/(size.x*size.y));
    float4 color=radiance[p], mv=motionHit[p];
    outColor[id.xy]=float4(clamp(color.rgb,0,65504),1);
    outDepth[id.xy]=saturate(depthMap.x+depthMap.y/max(.0001,color.w));
    outMotion[id.xy]=clamp(mv.xy,-16384,16384);
    if(mode==2) {
        float4 nr=normalRoughness[p];
        outNormal[id.xy]=float4(nr.xyz*rsqrt(max(1e-10,dot(nr.xyz,nr.xyz))),saturate(nr.w));
        outDiffuse[id.xy]=float4(saturate(diffuse[p].rgb),1);
        outSpecular[id.xy]=float4(saturate(specular[p].rgb),1);
        outHit[id.xy]=clamp(mv.z,0,65504);
    }
}
