// Only trusted code owns the resources, thread sizes, sorting and draw arguments.
#if defined(SPRITE_VERTEX) || defined(SPRITE_PIXEL)
struct Billboard {
    float4 pos:SV_Position;
    float2 xy:TEXCOORD0;
    float4 color:COLOR0;
    float2 depth:TEXCOORD1;
};
#ifdef SPRITE_VERTEX
StructuredBuffer<float4> streamInstances:register(t0);
Billboard main(uint vert:SV_VertexID,uint index:SV_InstanceID) {
    Billboard o;
    float4 instancePos=streamInstances[index*2];
    float3 v=instancePos.xyz-eye;
    float3 f=normalize(RayData(.5).xyz);
    float3 x=normalize(RayData(float2(.75,.5)).xyz);
    float3 y=normalize(RayData(float2(.5,.75)).xyz);
    x=x/max(.0001,dot(f,x))-f;
    y=y/max(.0001,dot(f,y))-f;
    float z=dot(f,v);
    float2 basis=float2(dot(x,x),dot(y,y));
    float2 center=.5+.25*float2(dot(x,v),dot(y,v))/(max(.001,z)*max(.000001,basis));
    float2 radius=.25*instancePos.w/(max(.001,z)*sqrt(max(.000001,basis)));
    float2 pixels=radius/pixel;
    o.xy=float2(vert==1||vert==4||vert==5?1:-1,vert==2||vert==3||vert==5?1:-1);
    float2 uv=center+o.xy*pixel*clamp(pixels,.75,32);
    o.pos=float4(uv*float2(2,-2)+float2(-1,1),0,1);
    if(z<=.01)o.pos=float4(2,2,0,1);
    o.color=streamInstances[index*2+1];
    o.color.a*=saturate(pixels.x*1.35);
    o.depth=float2(length(v),instancePos.w);
    return o;
}
#else
Texture2D<float> streamDepth:register(t10);
float4 main(Billboard v):SV_Target {
    float d=dot(v.xy,v.xy);
    float a=1-smoothstep(.25,1,d);
    float l=sqrt(saturate(1-d));
    float depth=streamDepth.Load(int3(int2(v.pos.xy),0));
    float clipDepth=min(depth,RayData(v.pos.xy*pixel).w);
    float fade=1-smoothstep(.25,2,(v.depth.x-clipDepth)/max(.0001,v.depth.y));
    return float4(v.color.rgb*(.76+.24*l),v.color.a*a*fade);
}
#endif
#else
RWStructuredBuffer<float4> streamItems:register(u0);
RWBuffer<uint> streamBins:register(u1);
RWBuffer<int> streamGrid:register(u2);
RWTexture3D<float4> streamMap:register(u3);
RWStructuredBuffer<float4> streamSprites:register(u4);
RWBuffer<int> reductions:register(u7);
#define RANKS (2*BINS+512)
#define COUNT_AT (RANKS+3*CAP)
uint Items(){return Param(15).x>=1?uint(min(Param(15).x,(float)CAP)):CAP;}
uint BinCount(){return BINS;}
uint Iteration(){return uint(liveSize.w);}
#ifdef MAKE_ARGS
RWBuffer<uint> streamArgs:register(u5);
[numthreads(1,1,1)] void main() {
    streamArgs[0]=6;streamArgs[1]=min(SPRITES,streamBins[COUNT_AT]);
    streamArgs[2]=0;streamArgs[3]=0;
}
#elif defined(SCAN) && SCAN<3
// Two-level exclusive scan. The dispatch boundary synchronizes all blocks.
groupshared uint streamScan[512];
[numthreads(512,1,1)] void main(uint id:SV_DispatchThreadID,uint lane:SV_GroupIndex) {
#if SCAN==1
    uint value=id<BINS?streamBins[id]:0;
#else
    uint value=streamBins[2*BINS+id];
#endif
    streamScan[lane]=value;
    GroupMemoryBarrierWithGroupSync();
    [unroll] for(uint i=1;i<512;i*=2){
        uint add=lane>=i?streamScan[lane-i]:0;
        GroupMemoryBarrierWithGroupSync();
        streamScan[lane]+=add;
        GroupMemoryBarrierWithGroupSync();
    }
#if SCAN==1
    if(id<BINS)streamBins[BINS+id]=streamScan[lane]-value;
    if(lane==511)streamBins[2*BINS+id/512]=streamScan[lane];
#else
    streamBins[2*BINS+id]=streamScan[lane]-value;
#endif
}
#else
void ReportAdd(int k,int v){if(k>=0 && k<64)InterlockedAdd(reductions[k],v);}
void ReportMax(int k,int v){if(k>=0 && k<64)InterlockedMax(reductions[k],v);}
float4 Item(uint id,uint slot){return id<Items()&&slot<8?streamItems[slot*CAP+id]:0;}
void Store(uint id,uint slot,float4 value){
    if(id<Items()&&slot<8)streamItems[slot*CAP+id]=all(isfinite(value))?value:0;
}
// Pool unused item records as coalesced scratch pages. Never alias live records.
uint Pages(){return (CAP/Items()-1)*8;}
float4 Page(uint id,uint page){
    if(id>=Items()||page>=Pages())return 0;
    uint row=id+(page/8+1)*Items();
    return row<CAP?streamItems[(page%8)*CAP+row]:0;
}
void SavePage(uint id,uint page,float4 value){
    if(id>=Items()||page>=Pages())return;
    uint row=id+(page/8+1)*Items();
    if(row<CAP)streamItems[(page%8)*CAP+row]=all(isfinite(value))?value:0;
}
void Bin(uint id,uint key){
    if(id>=Items()||key>=BINS)return;
    uint rank;
    InterlockedAdd(streamBins[key],1,rank);
    streamBins[RANKS+id]=key+1;
    streamBins[RANKS+CAP+id]=rank;
}
uint2 Range(uint key){
    if(key>=BINS)return 0;
    uint start=streamBins[BINS+key]+streamBins[2*BINS+key/512];
    return uint2(min(start,CAP),min(streamBins[key],CAP-min(CAP,start)));
}
uint Sorted(uint offset){return offset<CAP?streamBins[RANKS+2*CAP+offset]:CAP;}
int Offset(int3 q){int3 s=GridSize();return 2*(q.x+s.x*(q.y+s.y*q.z));}
void ScatterOne(int3 q,int c,int v){
    if(any(q<0)||any(q>=GridSize())||uint(c)>1||v==0)return;
    InterlockedAdd(streamGrid[Offset(q)+c],v);
}
int ReadOne(int3 q,int c){
    if(any(q<0)||any(q>=GridSize())||uint(c)>1)return 0;
    return streamGrid[Offset(q)+c];
}
void Sprite(float3 p,float radius,float4 rgba){
    if(SPRITES==0||radius<=0||rgba.a<=0||!all(isfinite(float4(p,radius)))||!all(isfinite(rgba)))return;
    uint at;
    InterlockedAdd(streamBins[COUNT_AT],1,at);
    if(at<SPRITES){
        streamSprites[2*at]=float4(p,min(radius,100));
        streamSprites[2*at+1]=clamp(rgba,0,64);
    }
}
[numthreads(128,1,1)] void main(uint dispatchIndex:SV_DispatchThreadID){
    const uint id=dispatchIndex;
#if defined(SCAN)
    if(id>=Items())return;
    uint key=streamBins[RANKS+id]-1;
    if(key<BINS){
        uint dst=Range(key).x+streamBins[RANKS+CAP+id];
        if(dst<CAP)streamBins[RANKS+2*CAP+dst]=id;
    }
#else
    uint3 dim=FIELD_SIZE;
    const int3 cell=int3(id%dim.x,(id/dim.x)%dim.y,id/(dim.x*dim.y));
#if MODE==3 || MODE==11
    if(cell.z>=int(dim.z))return;
#elif MODE==2
    if(id>=BINS)return;
#elif MODE==4
    if(id!=0)return;
#else
    if(id>=Items())return;
#endif
    float4 voxel=0;
    // STREAM_BODY
#if MODE==11
    streamMap[cell]=all(isfinite(voxel))?clamp(voxel,-65504,65504):0;
#endif
#endif
}
#endif
#endif
