#pragma once
// Inside the guarded Unity process. Only this fixed conversion shader can unpack guides.
#include <atomic>
#include <mutex>
#include <cmath>
#include <fstream>
#include <filesystem>
#include "ReconstructionCS.h"
#include "ReconstructionWire.h"

namespace reconstruction {
using Microsoft::WRL::ComPtr;
struct Client {
    std::mutex gate;
    Channel* channel=nullptr;
    Link link{};
    bool failed=false;
    bool connect() {
        wchar_t exe[32768]{};
        DWORD n=GetModuleFileNameW(nullptr,exe,32768);
        if(!n || n>=32768)return false;
        std::ifstream file(std::filesystem::path(exe).parent_path()/L"reconstruction.bin",std::ios::binary);
        if(!file.read(reinterpret_cast<char*>(&link),sizeof link))return false;
        channel=static_cast<Channel*>(MapViewOfFile(link.mapping,FILE_MAP_READ|FILE_MAP_WRITE,0,0,sizeof(Channel)));
        return channel!=nullptr;
    }
    Reply send(const Command& command) {
        std::lock_guard<std::mutex> lock(gate);
        if(!failed && (channel || connect())) {
            channel->command=command;
            if(SetEvent(link.send) && WaitForSingleObject(link.receive,command.action==Open?10000:3000)==WAIT_OBJECT_0)
                return channel->reply;
        }
        failed=true;
        Reply reply{};reply.status=-6;
        return reply;
    }
};
inline Client client;

// The guide conversion uses the D3D11 immediate context. Save Unity's whole pipeline, including UAVs
// and predication, and restore it on every exit, even when evaluation fails.
struct ScopedState {
    ID3D11DeviceContext1* ctx;
    ComPtr<ID3DDeviceContextState> previous;
    ScopedState(ID3D11DeviceContext1* c,ID3DDeviceContextState* state):ctx(c) {
        ctx->SwapDeviceContextState(state,&previous);
    }
    ~ScopedState() { ctx->ClearState();ctx->SwapDeviceContextState(previous.Get(),nullptr); }
};
struct Session {
    ComPtr<ID3D11Device1> device;
    ComPtr<ID3D11DeviceContext1> ctx;
    ComPtr<ID3DDeviceContextState> state;
    ComPtr<ID3D11ComputeShader> unpack;
    ComPtr<ID3D11Buffer> constants;
    ComPtr<ID3D11Texture2D> inputs[7],output;
    ComPtr<ID3D11UnorderedAccessView> destinations[7];
    ComPtr<ID3D11ShaderResourceView> image;

    Command command{};
    ComPtr<ID3D11Fence> fence;
    ComPtr<ID3D11DeviceContext4> producer;
    HardwarePath::Shared done;
    UINT64 serial=0;
    int mode=0,error=-1;
    UINT width=0,height=0;
    ~Session() {
        if(command.id) { command.action=Release;client.send(command); }
    }
    bool configure(ID3D11Device* dev,ID3D11DeviceContext* live,UINT w,UINT h,const Request& r) {
        ComPtr<IDXGIDevice> dxgi;
        ComPtr<IDXGIAdapter> adapter;
        ComPtr<ID3D11Device5> api;
        DXGI_ADAPTER_DESC ad{};
        D3D_FEATURE_LEVEL level=dev->GetFeatureLevel();
        done.h=CreateEventW(nullptr,FALSE,FALSE,nullptr);
        if(!done.h || FAILED(dev->QueryInterface(IID_PPV_ARGS(&dxgi))) || FAILED(dxgi->GetAdapter(&adapter)) ||
           FAILED(adapter->GetDesc(&ad)) || ad.VendorId!=0x10de ||
           FAILED(dev->QueryInterface(IID_PPV_ARGS(&api))) || FAILED(live->QueryInterface(IID_PPV_ARGS(&producer))) ||
           FAILED(api->CreateFence(0,D3D11_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence))) ||
           FAILED(dev->QueryInterface(IID_PPV_ARGS(&device))) || FAILED(live->QueryInterface(IID_PPV_ARGS(&ctx))) ||
           FAILED(device->CreateDeviceContextState(0,&level,1,D3D11_SDK_VERSION,__uuidof(ID3D11Device),nullptr,&state)))return false;
        command={r,ad.AdapterLuid,w,h,Open,0};
        auto response=client.send(command);
        command.id=response.id;
        error=response.status<0?response.status:-7;
        bool ready=response.id!=0 && response.status==0;
        for(int i=0;i<8;i++) if(response.textures[i]) {
            auto& tex=i==7?output:inputs[i];
            if(FAILED(device->OpenSharedResource1(response.textures[i],IID_PPV_ARGS(&tex))))ready=false;
            CloseHandle(response.textures[i]);
        }
        if(!ready || !output)return false;
        error=-8;
        if(FAILED(dev->CreateShaderResourceView(output.Get(),nullptr,&image)))return false;
        error=-9;
        for(int i=0;i<(mode==2?7:3);i++)
            if(!inputs[i] || FAILED(dev->CreateUnorderedAccessView(inputs[i].Get(),nullptr,&destinations[i])))return false;
        if(FAILED(dev->CreateComputeShader(UnpackReconstruction,sizeof UnpackReconstruction,nullptr,&unpack)))return false;
        D3D11_BUFFER_DESC cb{};
        cb.ByteWidth=16;cb.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        if(FAILED(dev->CreateBuffer(&cb,nullptr,&constants)))return false;

        error=0;
        return true;
    }
    bool evaluate(Request& r,ID3D11ShaderResourceView** volumes) {
        ScopedState scope(ctx.Get(),state.Get());
        struct {float a,b;UINT type,pad;} data{r.projection[10],r.projection[14],UINT(mode),0};
        ctx->UpdateSubresource(constants.Get(),0,nullptr,&data,0,0);
        ctx->CSSetConstantBuffers(0,1,constants.GetAddressOf());
        ctx->CSSetShader(unpack.Get(),nullptr,0);
        ctx->CSSetShaderResources(0,5,volumes);
        ID3D11UnorderedAccessView* dest[7]{};
        for(int i=0;i<7;i++)dest[i]=destinations[i].Get();
        ctx->CSSetUnorderedAccessViews(0,7,dest,nullptr);
        ctx->Dispatch((width+7)/8,(height+7)/8,1);
        ctx->ClearState();

        // Local completion only. The helper never waits on a player-supplied GPU fence.
        if(FAILED(producer->Signal(fence.Get(),++serial)) || FAILED(fence->SetEventOnCompletion(serial,done.h)))return false;
        producer->Flush();
        if(WaitForSingleObject(done.h,2000)!=WAIT_OBJECT_0)return false;
        command.frame=r;command.action=Frame;
        return client.send(command).status==mode;
    }
};
struct Pipeline {
    std::unique_ptr<Session> instance;
    std::atomic<int> status{0};
    void disable() {
        instance.reset();
        status=0;
    }
    ID3D11ShaderResourceView* run(ID3D11Device* dev,ID3D11DeviceContext* live,Request& r,
        ID3D11ShaderResourceView** volumes,UINT w,UINT h,UINT capacity) {
        if(!(r.mode==1 || r.mode==2) || !(r.width>=128 && r.width<=float(w) && r.height>=72 && r.height<=float(h)) ||
           w>4096 || h>4096 || w*h>8847360 || UINT(r.width)*UINT(r.height)>capacity ||
           !(std::abs(r.jitterX)<=1 && std::abs(r.jitterY)<=1)) {status=-1;return nullptr;}
        if(!instance || instance->width!=UINT(r.width) || instance->height!=UINT(r.height) || instance->mode!=int(r.mode)) {
            instance.reset();
            auto next=std::make_unique<Session>();
            next->mode=int(r.mode);next->width=UINT(r.width);next->height=UINT(r.height);
            next->configure(dev,live,w,h,r);
            instance=std::move(next);
        }
        if(!instance->error && !instance->evaluate(r,volumes))instance->error=-5;
        status=instance->error?instance->error:instance->mode;
        return instance->error?nullptr:instance->image.Get();
    }
};
}
