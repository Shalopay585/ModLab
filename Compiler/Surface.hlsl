// One trusted binding layout for every material. All colors and masks are linear.
Texture2D sourceMap : register(t0);
SamplerState repeatSampler : register(s0);
cbuffer Clock : register(b0) { float time; float pixel; float2 padding; };
float3 Photo(float2 uv) {
    // Mirrored edge crossfade on a wrapped tile softens residual generation seams.
    float2 t=frac(uv);
    float2 fade=0.5*(1-smoothstep(0,0.045,min(t,1-t)));
    float2 opposite=1-t;
    float3 a=sourceMap.SampleLevel(repeatSampler,t,0).rgb;
    float3 b=sourceMap.SampleLevel(repeatSampler,float2(opposite.x,t.y),0).rgb;
    float3 c=sourceMap.SampleLevel(repeatSampler,float2(t.x,opposite.y),0).rgb;
    float3 d=sourceMap.SampleLevel(repeatSampler,opposite,0).rgb;
    return lerp(lerp(a,b,fade.x),lerp(c,d,fade.x),fade.y);
}
float HeightAt(float2 uv) { return sqrt(saturate(dot(Photo(uv),float3(.2126,.7152,.0722)))); }
float Noise(float2 p) {
    float3 a=frac(p.xyx*.1031);
    a+=dot(a,a.yzx+33.33);
    return frac((a.x+a.y)*a.z);
}
struct Surface {
    float3 color, normal, emission;
    float metallic, roughness, ao, height;
};
struct Outputs {
    float4 albedo : SV_Target0;
    float4 normal : SV_Target1;
    float4 masks : SV_Target2;
    float4 relief : SV_Target3;
    float4 emission : SV_Target4;
};
void Shade(float2 uv, inout Surface s) {
    // AUTHOR_BODY
}
Outputs main(float4 pos : SV_Position) {
    float2 uv=pos.xy*pixel;
    float2 dx=float2(pixel,0),dy=dx.yx;
    float l=HeightAt(uv-dx),r=HeightAt(uv+dx),u=HeightAt(uv-dy),d=HeightAt(uv+dy);
    float h=HeightAt(uv);
    float cavity=saturate(((l+r+u+d)*.25-h)*3);
    Surface s;
    s.color=Photo(uv);
    s.height=h;
    s.normal=normalize(float3((l-r)*2,(u-d)*2,1));
    s.ao=1-.68*cavity;
    s.roughness=saturate(.72+.18*(.5-h)+.2*cavity);
    s.metallic=0; s.emission=0;
    Shade(uv,s);
    Outputs o;
    o.albedo=float4(saturate(s.color),1);
    o.normal=float4(normalize(s.normal+float3(0,0,.0001))*.5+.5,1);
    o.masks=saturate(float4(s.metallic,s.ao,0,1-s.roughness));
    o.relief=float4(0,saturate(s.height),0,1);
    o.emission=float4(saturate(s.emission),1);
    return o;
}
