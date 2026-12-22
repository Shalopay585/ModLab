// Trusted generated-pattern fixture only. Never load a user asset or job.
#include <cstdio>
#include "../Sandbox/MaterialGPU.cpp"
#include <d3dcompiler.h>
#include <fstream>
#include <iostream>
#include <vector>
#include <DirectXPackedVector.h>
int wmain(int argc,wchar_t** argv) {
    if(argc!=2)return 1;
    std::ifstream file(argv[1]);
    std::string source((std::istreambuf_iterator<char>(file)),{});
    source="#define EXTENDED_FIELD\n"+source;
    source.replace(source.find("// FIELD_BODY"),13,R"(
        float2 p=(uvw.xy-.5)*float2(GridSize().xy)+Param(4).zw;
        float2 edge=.1+.6*smoothstep(-2,2,p);
        voxel=float4(edge,.3,4);
        aux=float4(0,0,2,0);
        extra=float4(0,0,-1,.2);
        detail=.6; mist=.04;
    )");
    source.replace(source.find("// PIXEL_BODY"),13,"layer=Reconstructed(uv);");
    std::vector<BYTE> program;
    for(int i=0;i<2;i++) {
        if(i)source="#define VOLUME_KERNEL\n#define MULTI_FIELD\n"+source;
        ComPtr<ID3DBlob> code,log;
        if(FAILED(D3DCompile(source.data(),source.size(),nullptr,nullptr,nullptr,"main",i?"cs_5_0":"ps_5_0",0,0,&code,&log))) {
            if(log)std::cerr<<static_cast<char*>(log->GetBufferPointer());
            return 2;
        }
        auto bytes=static_cast<const BYTE*>(code->GetBufferPointer());
        program.insert(program.end(),bytes,bytes+code->GetBufferSize());
    }
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
#ifdef MODLAB_DX12
    ComPtr<ID3D12Device> native;
    ComPtr<ID3D12CommandQueue> queue;
    D3D12_COMMAND_QUEUE_DESC direct{};
    auto bridge=std::make_shared<modlab12::Device>();
    if(FAILED(D3D12CreateDevice(nullptr,D3D_FEATURE_LEVEL_11_0,IID_PPV_ARGS(&native))) ||
       FAILED(native->CreateCommandQueue(&direct,IID_PPV_ARGS(&queue))) ||
       !bridge->open(native.Get(),queue.Get()))return 20;
    modlab12::current=bridge;
    modlab12::eventBase=100;
    dev=bridge->api;ctx=bridge->context;
    ComPtr<ID3D12Resource> resources[3];
#else
    if(FAILED(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&dev,nullptr,&ctx)))return 3;
#endif
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width=768;desc.Height=432;desc.SampleDesc.Count=desc.ArraySize=desc.MipLevels=1;
    desc.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;desc.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
    ComPtr<ID3D11Texture2D> tex[3],readback;
    ID3D11Resource* maps[4]{};
    for(int i=0;i<3;i++){
#ifdef MODLAB_DX12
        D3D12_HEAP_PROPERTIES heap{};heap.Type=D3D12_HEAP_TYPE_DEFAULT;
        D3D12_RESOURCE_DESC texture{};
        texture.Dimension=D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        texture.Width=desc.Width;texture.Height=desc.Height;texture.Format=desc.Format;
        texture.MipLevels=texture.SampleDesc.Count=texture.DepthOrArraySize=1;
        texture.Flags=D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        auto state=i==2?D3D12_RESOURCE_STATE_RENDER_TARGET:
            D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE|D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        if(FAILED(native->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_NONE,&texture,state,nullptr,IID_PPV_ARGS(&resources[i]))))return 21;
        maps[i]=reinterpret_cast<ID3D11Resource*>(resources[i].Get());
#else
        if(FAILED(dev->CreateTexture2D(&desc,nullptr,&tex[i])))return 4;
        maps[i]=tex[i].Get();
#endif
    }
    desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;desc.BindFlags=0;
    if(FAILED(dev->CreateTexture2D(&desc,nullptr,&readback)))return 5;
    reconstruction::Command bad{};
    bad.action=reconstruction::Open;
    bad.frame.width=bad.frame.height=10000;
    if(reconstruction::client.send(bad).status!=-1)return 13;
    // Compare a fixed edge over a complete sequence. The first half intentionally
    // supplies the ray sample offset as viewport jitter, the second its opposite.
    float ranges[3][2][2]{};
    int errors=0;
    for(int trial=0;trial<3;trial++) {
        int mode=trial==1?1:2;
        int w=trial==0?768:512,h=w*9/16;
        std::cerr<<"Trial "<<trial<<std::endl;
        int dims[]={w,h,1,2,0};
        std::unique_ptr<Handle,decltype(&ReleaseView)> handle(CreateFieldView(maps,program.data(),int(program.size()),dims,nullptr,0),ReleaseView);
        if(!handle)return 6;
        float params[108]{};
        params[1]=1.f/768;params[2]=1.f/432;params[36]=float(w);params[37]=float(h);params[38]=1;
        params[41]=1;params[42]=2;
        reconstruction::Request r{};
        r.width=float(w);r.height=float(h);r.mode=float(mode);r.ms=16;
        r.view[0]=r.view[5]=r.view[10]=r.view[15]=1;
        r.projection[0]=.9f;r.projection[5]=1.6f;r.projection[10]=1.001f;r.projection[11]=1;r.projection[14]=-.1001f;
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_LINELIST);
        for(int sign=0;sign<2;sign++) {
          float low[]={1000,1000},high[]={-1000,-1000};
          for(int n=0;n<64;n++) {
            auto halton=[&](int base) {
                float j=-.5f,scale=1;
                for(int i=n+1;i;i/=base) {scale/=base;j+=(i%base)*scale;}
                return j;
            };
            params[62]=halton(2);params[63]=halton(3);
            r.jitterX=sign?-params[62]:params[62];r.jitterY=sign?-params[63]:params[63];r.reset=n==0;
            auto packet=QueueReconstruction(handle.get(),params,&r);
            if(!packet)return 7;
            DrawView(0,packet);
            D3D11_PRIMITIVE_TOPOLOGY topology{};
            ctx->IAGetPrimitiveTopology(&topology);
            if(topology!=D3D11_PRIMITIVE_TOPOLOGY_LINELIST)return 8;
            int status=ReconstructionStatus(handle.get());
            if(status!=mode){
                return trial*20+100-status;
            }
            if(n<16)continue;
#ifdef MODLAB_DX12
            {
                auto& wrapped=(*handle)->shared;
                modlab12::Textures::Access access(wrapped);
                ctx->CopyResource(readback.Get(),wrapped.maps[2]);
            }
#else
            ctx->CopyResource(readback.Get(),tex[2].Get());
#endif
            D3D11_MAPPED_SUBRESOURCE mapped{};
            if(FAILED(ctx->Map(readback.Get(),0,D3D11_MAP_READ,0,&mapped)))return 9;
            for(int axis=0;axis<2;axis++) {
                float edge=0;
                for(int d=-7;d<=7;d++) {
                    int x=384+(axis?48:d),y=216+(axis?d:48);
                    auto pixel=reinterpret_cast<unsigned short*>(static_cast<BYTE*>(mapped.pData)+y*mapped.RowPitch)+x*4;
                    float v=DirectX::PackedVector::XMConvertHalfToFloat(pixel[axis]);
                    if(!std::isfinite(v) || pixel[3]!=0x3c00 || (d==-7 && v>.25f) || (d==7 && v<.55f))errors++;
                    edge+=v/.6f;
                }
                low[axis]=(std::min)(low[axis],edge);
                high[axis]=(std::max)(high[axis],edge);
            }
            ctx->Unmap(readback.Get(),0);
          }
          for(int axis=0;axis<2;axis++) ranges[trial][sign][axis]=high[axis]-low[axis];
        }
        auto off=QueueFieldView(handle.get(),params);
        if(!off)return 10;
        DrawView(0,off);
        if(ReconstructionStatus(handle.get())!=0 || (*handle)->reconstruction.instance)return 11;
    }
    wchar_t scratch[32768]{};
    if(!GetEnvironmentVariableW(L"MODLAB_SCRATCH",scratch,32768))return 14;
    std::ofstream out(std::filesystem::path(scratch)/L"edges.bin",std::ios::binary);
    if(!out.write(reinterpret_cast<char*>(ranges),sizeof ranges))return 15;
    return errors?12:0;
}
