// Trusted Unity rendering plug-in. Only the supervised player runs approved shader
// bytecode. Map passes and camera passes have separate fixed binding layouts.
#include <d3d11.h>
#include <wrl/client.h>
#include <memory>
#include <new>
#include "MaterialVertex.h"
#include "HardwarePath.h"
#include "FieldTelemetry.h"
#include "StreamPass.h"
#include "GraphPass.h"
#ifdef MODLAB_DX12
#include "UnityDX12.h"
#ifdef MODLAB_RTXPT
#include "RtxScene.h"
#endif
#endif
#ifdef MODLAB_NGX
#include "Reconstruction.h"
#endif
using Microsoft::WRL::ComPtr;
struct Pass {
#ifdef MODLAB_DX12
    modlab12::Textures shared;
#endif
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> deferred;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11SamplerState> sampler;
    ComPtr<ID3D11RasterizerState> raster;
    ComPtr<ID3D11Buffer> parameters;
    ComPtr<ID3D11ShaderResourceView> photo;
    ComPtr<ID3D11RenderTargetView> targets[5];
    ComPtr<ID3D11ShaderResourceView> rays,geometry;
    ComPtr<ID3D11ComputeShader> compute;
    ComPtr<ID3D11UnorderedAccessView> output[2];
    ComPtr<ID3D11ShaderResourceView> field[2];
    ComPtr<ID3D11UnorderedAccessView> auxiliary[2][5],scatter;
    ComPtr<ID3D11ShaderResourceView> channels[2][5];
    std::unique_ptr<FieldTelemetry> stats;
    std::unique_ptr<GraphPass> graph;
    std::unique_ptr<StreamPass> stream;
#ifdef MODLAB_NGX
    reconstruction::Pipeline reconstruction;
    UINT reconstructionCapacity=0;
#endif
    static constexpr UINT fieldBytes=27*16;
    std::unique_ptr<HardwarePath> hardware;
    bool scenePath=false;
#if defined(MODLAB_DX12) && defined(MODLAB_RTXPT)
    std::unique_ptr<RtxScene> pathScene;
#endif
    UINT phases=1;
    UINT groups[3]{},current=0;
    bool first=true;
    UINT size=0,height=0;
    // DXBC stores its container length after magic, checksum and version.
    static UINT programSize(const BYTE* data,UINT available) {
        if(available<32 || memcmp(data,"DXBC",4)) return 0;
        UINT n=0;memcpy(&n,data+24,sizeof n);
        return n>=32 && n<=available?n:0;
    }
    bool createField(const BYTE* data,UINT length,const int* dims) {
        if(programSize(data,length)!=length ||
           FAILED(device->CreateComputeShader(data,length,nullptr,&compute))) return false;
        D3D11_TEXTURE3D_DESC desc{};
        if(!dims) return false;
        for(int i=0;i<3;i++) {
            if(dims[i]<1 || dims[i]>D3D11_REQ_TEXTURE3D_U_V_OR_W_DIMENSION) return false;
            groups[i]=static_cast<UINT>((dims[i]+3)/4);
        }
        desc.Width=dims[0];desc.Height=dims[1];desc.Depth=dims[2];desc.MipLevels=1;
#ifdef MODLAB_NGX
        if(stats && UINT64(desc.Width)*desc.Height*desc.Depth>8388608) return false;
        if(stats)reconstructionCapacity=desc.Width*desc.Height*desc.Depth;
#endif
        desc.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
        desc.BindFlags=D3D11_BIND_UNORDERED_ACCESS|D3D11_BIND_SHADER_RESOURCE;
        if(phases>1) {
            UINT64 cells=UINT64(desc.Width)*desc.Height*desc.Depth;
            if(cells>(stats?8388608u:33554432u)) return false;
            if(stats && !stats->init(device.Get())) return false;
            D3D11_BUFFER_DESC b{}; b.ByteWidth=UINT((stats?64:16)*cells); b.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
            D3D11_UNORDERED_ACCESS_VIEW_DESC u{};u.Format=DXGI_FORMAT_R32_SINT;
            u.ViewDimension=D3D11_UAV_DIMENSION_BUFFER; u.Buffer.NumElements=b.ByteWidth/4;
            ComPtr<ID3D11Buffer> storage;
            if(FAILED(device->CreateBuffer(&b,nullptr,&storage)) ||
               FAILED(device->CreateUnorderedAccessView(storage.Get(),&u,&scatter))) return false;
            for(UINT a=0;a<2;a++) for(UINT c=0;c<(stats?5u:2u);c++) {
                ComPtr<ID3D11Texture3D> t;
                if(FAILED(device->CreateTexture3D(&desc,nullptr,&t)) ||
                   FAILED(device->CreateUnorderedAccessView(t.Get(),nullptr,&auxiliary[a][c])) ||
                   FAILED(device->CreateShaderResourceView(t.Get(),nullptr,&channels[a][c]))) return false;
            }
        }
        for(UINT i=0;i<2;i++) {
            ComPtr<ID3D11Texture3D> volume;
            if(FAILED(device->CreateTexture3D(&desc,nullptr,&volume)) ||
               FAILED(device->CreateUnorderedAccessView(volume.Get(),nullptr,&output[i])) ||
               FAILED(device->CreateShaderResourceView(volume.Get(),nullptr,&field[i]))) return false;
        }
        return true;
    }
    bool screen=false;
    bool init(ID3D11Resource** maps, const void* program, int length,bool viewPass=false,const int* dims=nullptr) {
        screen=viewPass;
#ifdef MODLAB_DX12
        if(!shared.init(maps,screen))return false;
        if(shared.owner)maps=shared.maps;
#endif
        maps[0]->GetDevice(&device);
        if(!device || device->GetCreationFlags()&D3D11_CREATE_DEVICE_SINGLETHREADED) return false;
        const auto* bytes=static_cast<const BYTE*>(program);
        const UINT total=static_cast<UINT>(length);
        const UINT pixel=programSize(bytes,total);
        if(!pixel)return false;
        if(total-pixel>=16 && stats && !memcmp(bytes+pixel,"RTX2",4)){
#if defined(MODLAB_DX12) && defined(MODLAB_RTXPT) && defined(MODLAB_NGX)
            if(!shared.owner || !dims || dims[4]!=0 || !stats->init(device.Get()))return false;
            pathScene=std::make_unique<RtxScene>();
            pathScene->init(*shared.owner,bytes+pixel,total-pixel,dims,field[0],channels[0]);
            reconstructionCapacity=pathScene->capacity;
            scenePath=true;
#else
            return false;
#endif
        }
        else if(total-pixel>=4 && stats && !memcmp(bytes+pixel,"STR1",4))stream=std::make_unique<StreamPass>();
        else if(total-pixel>=12 && stats && !memcmp(bytes+pixel,"GPU1",4))graph=std::make_unique<GraphPass>();
        else if(pixel!=total && (!screen || !createField(bytes+pixel,total-pixel,dims))) return false;
        if(FAILED(device->CreateDeferredContext(0,&deferred)) ||
           FAILED(device->CreateVertexShader(Fullscreen,sizeof Fullscreen,nullptr,&vs)) ||
           FAILED(device->CreatePixelShader(program,pixel,nullptr,&ps))) return false;
        D3D11_SAMPLER_DESC sample{};
        sample.Filter=D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sample.AddressU=sample.AddressV=sample.AddressW=screen?D3D11_TEXTURE_ADDRESS_CLAMP:D3D11_TEXTURE_ADDRESS_WRAP;
        sample.MaxLOD=D3D11_FLOAT32_MAX;
        sample.MaxAnisotropy=1; sample.ComparisonFunc=D3D11_COMPARISON_NEVER;
        D3D11_RASTERIZER_DESC rs{};
        rs.FillMode=D3D11_FILL_SOLID; rs.CullMode=D3D11_CULL_NONE; rs.DepthClipEnable=TRUE;
        D3D11_BUFFER_DESC buffer{};
        buffer.ByteWidth=stats?fieldBytes:screen?96:16; buffer.Usage=D3D11_USAGE_DYNAMIC;
        buffer.BindFlags=D3D11_BIND_CONSTANT_BUFFER; buffer.CPUAccessFlags=D3D11_CPU_ACCESS_WRITE;
        if(FAILED(device->CreateBuffer(&buffer,nullptr,&parameters)) ||
           FAILED(device->CreateSamplerState(&sample,&sampler)) ||
           FAILED(device->CreateRasterizerState(&rs,&raster))) return false;
        if(screen) {
            for(int i=0;i<4;i++) {
                if(i==3 && !maps[i]) break;
                ComPtr<ID3D11Texture2D> tex;
                if(!maps[i] || FAILED(maps[i]->QueryInterface(IID_PPV_ARGS(&tex)))) return false;
                D3D11_TEXTURE2D_DESC desc{};tex->GetDesc(&desc);
                if(!i){size=desc.Width;height=desc.Height;}
                if(i!=3 && (desc.Width!=size || desc.Height!=height || desc.SampleDesc.Count!=1 ||
                   (desc.Format!=DXGI_FORMAT_R16G16B16A16_FLOAT && desc.Format!=DXGI_FORMAT_R16G16B16A16_TYPELESS))) return false;
                if(i==2) {
                    D3D11_RENDER_TARGET_VIEW_DESC dst{};
                    dst.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;dst.ViewDimension=D3D11_RTV_DIMENSION_TEXTURE2D;
                    if(FAILED(device->CreateRenderTargetView(tex.Get(),&dst,&targets[0]))) return false;
                } else {
                    D3D11_SHADER_RESOURCE_VIEW_DESC src{};
                    src.Format=i==3?DXGI_FORMAT_R32G32B32A32_FLOAT:DXGI_FORMAT_R16G16B16A16_FLOAT;
                    src.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;src.Texture2D.MipLevels=1;
                    auto& target=i==0?photo:i==1?rays:geometry;
                    if(FAILED(device->CreateShaderResourceView(tex.Get(),&src,&target))) return false;
                }
            }
            if(graph) return stats->init(device.Get()) && graph->create(device.Get(),bytes+pixel,total-pixel,dims,size,height);
            if(stream) {
                if(!stats->init(device.Get()) || !stream->create(device.Get(),bytes+pixel,total-pixel,dims,size,height))return false;
                channels[0][0]=stream->image;
                field[0]=stream->image;
            }
            return true;
        }
        for(int i=0;i<6;i++) {
            ComPtr<ID3D11Texture2D> tex;
            if(FAILED(maps[i]->QueryInterface(IID_PPV_ARGS(&tex)))) return false;
            D3D11_TEXTURE2D_DESC desc{};tex->GetDesc(&desc);
            if(!i) size=desc.Width;
            if(desc.Width!=size || desc.Height!=size || desc.SampleDesc.Count!=1 ||
                (desc.Format!=DXGI_FORMAT_R8G8B8A8_UNORM && desc.Format!=DXGI_FORMAT_R8G8B8A8_TYPELESS)) return false;
            if(!i) {
                D3D11_SHADER_RESOURCE_VIEW_DESC view{};
                view.Format=DXGI_FORMAT_R8G8B8A8_UNORM; view.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;
                view.Texture2D.MipLevels=1;
                if(FAILED(device->CreateShaderResourceView(tex.Get(),&view,&photo))) return false;
            } else {
                D3D11_RENDER_TARGET_VIEW_DESC view{};
                view.Format=DXGI_FORMAT_R8G8B8A8_UNORM; view.ViewDimension=D3D11_RTV_DIMENSION_TEXTURE2D;
                if(FAILED(device->CreateRenderTargetView(tex.Get(),&view,&targets[i-1]))) return false;
            }
        }
        return true;
    }
    void draw(float seconds,const float* uniforms=nullptr
#ifdef MODLAB_NGX
        ,reconstruction::Request* request=nullptr
#endif
    ) {
#ifdef MODLAB_DX12
        modlab12::Textures::Access access(shared);
#endif
        auto ctx=deferred.Get();
        ComPtr<ID3D11DeviceContext> live;
        device->GetImmediateContext(&live);
        const UINT bytes=stats?fieldBytes:96;
        if(stats && !uniforms) return;
#if defined(MODLAB_DX12) && defined(MODLAB_RTXPT) && defined(MODLAB_NGX)
        RtxScene::Access pathAccess;
        if(pathScene){
            stats->begin(live.Get(),live.Get());
            live->Flush();
            try {
                pathScene->render(uniforms,request?request->mode:0,pathAccess);
            }catch(...){reconstruction.status=-6;return;}
            live->CopyResource(stats->counters.Get(),pathScene->feedback.Get());
            stats->middle(live.Get());
        }
#endif
        if(graph) {
            stats->begin(live.Get(),ctx);
            ctx->RSSetState(raster.Get());
            if(!graph->run(ctx,parameters.Get(),*stats,uniforms,first,photo.Get(),rays.Get(),geometry.Get(),targets[0].Get(),sampler.Get()))return;
            stats->finish(ctx);
            ComPtr<ID3D11CommandList> commands;
            if(FAILED(ctx->FinishCommandList(FALSE,&commands)))return;
            live->ExecuteCommandList(commands.Get(),TRUE);
            first=false;
            return;
        }
        D3D11_MAPPED_SUBRESOURCE mapped{};
        if(FAILED(ctx->Map(parameters.Get(),0,D3D11_MAP_WRITE_DISCARD,0,&mapped))) return;
        float values[]={seconds,1.f/size,0,0};
        if(uniforms) memcpy(mapped.pData,uniforms,bytes); else memcpy(mapped.pData,values,sizeof values);
        ctx->Unmap(parameters.Get(),0);
        if(stream) {
            stats->begin(live.Get(),ctx);
            stream->run(ctx,parameters.Get(),stats->view.Get(),uniforms,first);
            stats->middle(ctx);
            first=false;
        } else if(compute) {
            ctx->CSSetShader(compute.Get(),nullptr,0);
            ctx->CSSetConstantBuffers(0,1,parameters.GetAddressOf());
            if(stats) stats->begin(live.Get(),ctx);
            if(first) {
                const float zero[4]{};
                ctx->ClearUnorderedAccessViewFloat(output[current].Get(),zero);
                for(auto& view:auxiliary[current]) if(view) ctx->ClearUnorderedAccessViewFloat(view.Get(),zero);
            }
            ctx->CSSetSamplers(0,1,sampler.GetAddressOf());
            const UINT steps=stats?UINT(uniforms[41]):1;
            const UINT count=stats?UINT(uniforms[42]):phases;
            const UINT numRead=stats?6:3,numWrite=stats?8:4;
            for(UINT step=0;step<steps;step++) {
                if(scatter) { const UINT zero[4]{};ctx->ClearUnorderedAccessViewUint(scatter.Get(),zero); }
                for(UINT phase=0;phase<count;phase++) {
                    if(FAILED(ctx->Map(parameters.Get(),0,D3D11_MAP_WRITE_DISCARD,0,&mapped))) return;
                    memcpy(mapped.pData,uniforms,bytes);
                    auto v=static_cast<float*>(mapped.pData);
                    v[11]=float(phase);v[15]=first && step==0?1.f:0.f;
                    if(stats) {v[40]=float(step);v[7]=v[43];}
                    ctx->Unmap(parameters.Get(),0);
                    auto& src=channels[current];
                    ID3D11ShaderResourceView* read[]={field[current].Get(),src[0].Get(),src[1].Get(),src[2].Get(),src[3].Get(),src[4].Get()};
                    ctx->CSSetShaderResources(3,numRead,read);
                    current^=1;
                    auto& dest=auxiliary[current];
                    ID3D11UnorderedAccessView* write[]={output[current].Get(),dest[0].Get(),dest[1].Get(),scatter.Get(),
                        dest[2].Get(),dest[3].Get(),dest[4].Get(),stats?stats->view.Get():nullptr};
                    ctx->CSSetUnorderedAccessViews(0,numWrite,write,nullptr);
                    ctx->Dispatch(groups[0],groups[1],groups[2]);
                    ID3D11UnorderedAccessView* clear[8]{};
                    ctx->CSSetUnorderedAccessViews(0,numWrite,clear,nullptr);
                    ID3D11ShaderResourceView* none[6]{};
                    ctx->CSSetShaderResources(3,numRead,none);
                }
            }
            if(stats) stats->middle(ctx);
            first=false;
        }
#ifdef MODLAB_NGX
        if(request && stats && (compute || scenePath) && !stream) {
            ComPtr<ID3D11CommandList> computeList;
            if(FAILED(ctx->FinishCommandList(FALSE,&computeList)))return;
            live->ExecuteCommandList(computeList.Get(),TRUE);
            auto& src=channels[current];
            ID3D11ShaderResourceView* volumes[]={field[current].Get(),src[0].Get(),src[1].Get(),src[2].Get(),src[3].Get()};
            ID3D11ShaderResourceView* resolved=nullptr;
            try {resolved=reconstruction.run(device.Get(),live.Get(),*request,volumes,size,height,reconstructionCapacity);}
            catch(...) {reconstruction.status=-6;}
            ctx->PSSetShaderResources(10,1,&resolved);
        } else if(reconstruction.instance) reconstruction.disable();
#endif
        ID3D11RenderTargetView* out[5]{};
        for(int i=0;i<5;i++) out[i]=targets[i].Get();
        D3D11_VIEWPORT vp{0,0,float(size),float(screen?height:size),0,1};
        if(stream && stream->slots)out[1]=stream->depth.Get();
        ctx->OMSetRenderTargets(screen?(out[1]?2:1):5,out,nullptr);
        ctx->RSSetViewports(1,&vp); ctx->RSSetState(raster.Get());
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs.Get(),nullptr,0); ctx->PSSetShader(ps.Get(),nullptr,0);
        ctx->PSSetConstantBuffers(0,1,parameters.GetAddressOf());
        ID3D11ShaderResourceView* inputs[]={photo.Get(),rays.Get(),geometry.Get(),field[current].Get(),channels[current][0].Get(),channels[current][1].Get(),hardware?hardware->image.Get():nullptr,
            channels[current][2].Get(),channels[current][3].Get(),channels[current][4].Get()};
        ctx->PSSetShaderResources(0,stats?10:screen?7:1,inputs);
        ctx->PSSetSamplers(0,1,sampler.GetAddressOf());
        ctx->Draw(3,0);
        if(stream)stream->draw(ctx,out[0],rays.Get(),parameters.Get(),sampler.Get());
        if(stats) stats->finish(ctx);
        ComPtr<ID3D11CommandList> list;
        if(FAILED(ctx->FinishCommandList(FALSE,&list))) return;
        if(hardware) hardware->render(live.Get(),uniforms);
        live->ExecuteCommandList(list.Get(),TRUE);
        if(hardware) hardware->releaseRead(live.Get());
    }
};
using Handle=std::shared_ptr<Pass>;
struct Packet { Handle pass; float time; };
static void __stdcall Render(int eventId, void* data) {
#ifdef MODLAB_DX12
    if(eventId==modlab12::eventBase && static_cast<Packet*>(data)->pass->shared.owner) {
        static_cast<Packet*>(data)->pass->shared.prepare();
        return;
    }
#else
    (void)eventId;
#endif
    std::unique_ptr<Packet> packet(static_cast<Packet*>(data));
    packet->pass->draw(packet->time);
}
#define API extern "C" __declspec(dllexport)
API Handle* CreatePass(ID3D11Resource** maps,const void* code,int length) {
    if(!maps || !code || length<32 || length>1048576) return nullptr;
    for(int i=0;i<6;i++) if(!maps[i]) return nullptr;
    try {
        auto pass=std::make_shared<Pass>();
        if(pass->init(maps,code,length)) return new Handle(pass);
    } catch(...) {}
    return nullptr;
}
API void ReleasePass(Handle* handle) { delete handle; }
API Packet* QueuePass(Handle* handle,float time) { return new(std::nothrow) Packet{*handle,time}; }
API auto RenderCallback() { return &Render; }
struct ViewPacket {
    Handle pass;
    float params[108];
#ifdef MODLAB_NGX
    reconstruction::Request request{};
#endif
};
static void __stdcall DrawView(int eventId,void* data) {
#ifdef MODLAB_DX12
    if(eventId==modlab12::eventBase && static_cast<ViewPacket*>(data)->pass->shared.owner) {
        static_cast<ViewPacket*>(data)->pass->shared.prepare();
        return;
    }
#else
    (void)eventId;
#endif
    std::unique_ptr<ViewPacket> frame(static_cast<ViewPacket*>(data));
#ifdef MODLAB_NGX
    frame->pass->draw(0,frame->params,frame->request.mode?&frame->request:nullptr);
#else
    frame->pass->draw(0,frame->params);
#endif
}
API Handle* CreateView(ID3D11Resource** maps,const void* code,int length,const int* dims) {
    if(!maps || !maps[0] || !code || length<32 || length>1048576) return nullptr;
    try {
        auto pass=std::make_shared<Pass>();
        if(pass->init(maps,code,length,true,dims)) return new Handle(pass);
    } catch(...) {}
    return nullptr;
}
static Handle* CreateConfiguredView(ID3D11Resource** maps,const void* code,int length,const int* dims,const float* nodes,int count,bool extended) {
    if(!maps || !maps[0] || !code || length<32 || length>1048576 || !dims ||
        dims[3]<0 || dims[3]>128 || dims[4]<0 || dims[4]>8) return nullptr;
    try {
        auto pass=std::make_shared<Pass>();
        if(extended) {
            if(dims[3]<2) return nullptr;
            pass->stats=std::make_unique<FieldTelemetry>();
        }
        if(dims[3]>1) pass->phases=UINT(dims[3]);
        if(!pass->init(maps,code,length,true,dims)) return nullptr;
        if(dims[4] && nodes && count>0) {
            ID3D12CommandQueue* submission=nullptr;
#ifdef MODLAB_DX12
            if(pass->shared.owner)submission=pass->shared.owner->submission.Get();
#endif
            pass->hardware=HardwarePath::create(pass->device.Get(),pass->size,pass->height,nodes,count,dims[4],submission);
        }
        return new Handle(pass);
    } catch(...) { return nullptr; }
}
API Handle* CreateView2(ID3D11Resource** maps,const void* code,int length,const int* dims,const float* nodes,int count) {
    return CreateConfiguredView(maps,code,length,dims,nodes,count,false);
}
API Handle* CreateFieldView(ID3D11Resource** maps,const void* code,int length,const int* dims,const float* nodes,int count) {
    return CreateConfiguredView(maps,code,length,dims,nodes,count,true);
}
API int PollFieldStats(Handle* handle,int* counters,float* elapsed) {
    return handle && counters && elapsed && (*handle)->stats && (*handle)->stats->read(counters,elapsed)?1:0;
}
API ViewPacket* QueueFieldView(Handle* handle,const float* params) {
    if(!handle || !params || !(*handle)->stats || !(params[41]>=1 && params[41]<=4) ||
        !(params[42]>=2 && params[42]*params[41]<=float((*handle)->phases))) return nullptr;
    if((*handle)->graph && params[42]<float((*handle)->graph->ticks))return nullptr;
    if((*handle)->stream && !(*handle)->stream->fits(params,(*handle)->phases))return nullptr;
    auto frame=new(std::nothrow) ViewPacket{*handle,{}};
    if(frame) memcpy(frame->params,params,sizeof frame->params);
    return frame;
}
#ifdef MODLAB_NGX
API ViewPacket* QueueReconstruction(Handle* handle,const float* params,const reconstruction::Request* settings) {
    if(!settings || !handle || (!(*handle)->compute && !(*handle)->scenePath) || (*handle)->stream)return nullptr;
    auto frame=QueueFieldView(handle,params);
    if(frame)frame->request=*settings;
    return frame;
}
API int ReconstructionStatus(Handle* handle) {return handle?(*handle)->reconstruction.status.load():-1;}
#endif
API void ReleaseView(Handle* handle) { delete handle; }
API int RTXPTStatus(Handle* handle) {
    return handle && (*handle)->hardware?(*handle)->hardware->rtxptState.load():-1;
}
API ViewPacket* QueueView(Handle* handle,const float* params) {
    if(!handle || !params) return nullptr;
    auto frame=new(std::nothrow) ViewPacket{*handle,{}};
    if(frame) memcpy(frame->params,params,(*handle)->hardware?144:96);
    return frame;
}
API auto ViewCallback() { return &DrawView; }
