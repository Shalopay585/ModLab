// A mod supplies only a count. Draw geometry, group count limits and offsets
// come from the verified command, never from an unchecked indirect buffer.
StructuredBuffer<uint> requested:register(t0);
RWBuffer<uint> args:register(u0);
cbuffer Limits:register(b1) { uint4 limit; };
[numthreads(1,1,1)]
void main() {
    uint count=min(requested[0],limit.y);
    if(limit.w) { args[0]=limit.x; args[1]=count; args[2]=0; args[3]=0; }
    else { args[0]=(count+limit.x-1)/limit.x; args[1]=1; args[2]=1; args[3]=0; }
}
