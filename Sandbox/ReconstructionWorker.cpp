// NVIDIA DLSS via NGX. This software contains source code provided by NVIDIA Corporation.
// Fixed-function helper. Only this process initializes the SDK and owns the GPU resources.
#define NOMINMAX
#include <windows.h>
#include <d3d11_4.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <wrl/client.h>
#include <cmath>
#include <memory>
#include <algorithm>
#pragma comment(lib,"d3d11.lib")
#include "ReconstructionWire.h"
#pragma warning(push,0)
#include <nvsdk_ngx.h>
#include <nvsdk_ngx_helpers_d3d.h>
#include <nvsdk_ngx_helpers_dlssd_d3d.h>
#pragma warning(pop)

namespace reconstruction {
using Microsoft::WRL::ComPtr;

struct Session {
    NVSDK_NGX_Parameter* parameters=nullptr;
    NVSDK_NGX_Handle* feature=nullptr;
    ComPtr<ID3D12Device> ngx;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence;
    ComPtr<ID3D12Resource> shared[8];
    ComPtr<ID3D11Device> staging;
    ComPtr<ID3D11Texture2D> source[8];
    UINT64 serial=0;
    int mode=0,error=-1;
    UINT width=0,height=0;
    bool initialized=false,fresh=true;
    struct Owned {
        HANDLE h=nullptr;
        ~Owned(){if(h)CloseHandle(h);}
    } textures[8],done;
    ~Session() {
        if(feature) NVSDK_NGX_D3D12_ReleaseFeature(feature);
        if(parameters) NVSDK_NGX_D3D12_DestroyParameters(parameters);
        if(initialized) NVSDK_NGX_D3D12_Shutdown1(ngx.Get());
    }
    bool submit() {
        if(FAILED(list->Close()))return false;
        ID3D12CommandList* lists[]={list.Get()};
        queue->ExecuteCommandLists(1,lists);
        if(FAILED(queue->Signal(fence.Get(),++serial)) ||
           FAILED(fence->SetEventOnCompletion(serial,done.h)) || WaitForSingleObject(done.h,5000)!=WAIT_OBJECT_0)
            ExitProcess(3); // Never release in-flight work or wedge the player on a stalled queue.
        return fence->GetCompletedValue()==serial;
    }
    void transition(bool begin) {
        D3D12_RESOURCE_BARRIER barriers[8]{};
        UINT n=0;
        for(int i=0;i<8;i++) if(shared[i]) {
            auto& b=barriers[n++].Transition;
            b.pResource=shared[i].Get();
            b.StateBefore=D3D12_RESOURCE_STATE_COMMON;
            b.StateAfter=i==7?D3D12_RESOURCE_STATE_UNORDERED_ACCESS:D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
            if(!begin)std::swap(b.StateBefore,b.StateAfter);
        }
        list->ResourceBarrier(n,barriers);
    }

    static bool ok(NVSDK_NGX_Result r){return NVSDK_NGX_SUCCEED(r);}
    bool start(ID3D12Device* dev) {
        wchar_t location[32768]{},scratch[32768]{};
        DWORD len=GetModuleFileNameW(nullptr,location,32768);
        if(!len || len>=32768)return false;
        auto slash=wcsrchr(location,L'\\');
        if(!slash)return false;
        *slash=0;
        len=GetTempPathW(32768,scratch);
        if(!len || len>=32768)return false;
        const wchar_t* paths[]={location};
        NVSDK_NGX_FeatureCommonInfo info{};
        info.PathListInfo={paths,1};
        info.LoggingInfo.LoggingCallback=[](const char*,NVSDK_NGX_Logging_Level,NVSDK_NGX_Feature){};
        info.LoggingInfo.DisableOtherLoggingSinks=true;
        if(!ok(NVSDK_NGX_D3D12_Init_with_ProjectID("c9804626-9a43-19d4-d9b7-7f263f54048d",
             NVSDK_NGX_ENGINE_TYPE_UNITY,"6000.5.8f1",scratch,dev,&info)))return false;
        initialized=true;
        error=-2;
        if(!ok(NVSDK_NGX_D3D12_GetCapabilityParameters(&parameters)) || !parameters)return false;
        int available=0;
        return ok(parameters->Get(mode==2 ? NVSDK_NGX_Parameter_SuperSamplingDenoising_Available :
            NVSDK_NGX_Parameter_SuperSampling_Available,&available)) && available==1;
    }

    bool configure(const Command& command,HANDLE target,Reply& reply) {
        UINT w=command.targetW,h=command.targetH;
        width=UINT(command.frame.width);height=UINT(command.frame.height);
        mode=int(command.frame.mode);
        ComPtr<IDXGIFactory4> factory;
        ComPtr<IDXGIAdapter1> adapter;
        DXGI_ADAPTER_DESC1 desc{};
        D3D12_COMMAND_QUEUE_DESC q{};
        done.h=CreateEventW(nullptr,FALSE,FALSE,nullptr);
        if(!done.h || FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) ||
           FAILED(factory->EnumAdapterByLuid(command.adapter,IID_PPV_ARGS(&adapter))) ||
           FAILED(adapter->GetDesc1(&desc)) || desc.VendorId!=0x10de ||
           FAILED(D3D12CreateDevice(adapter.Get(),D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(&ngx))) ||
           FAILED(ngx->CreateCommandQueue(&q,IID_PPV_ARGS(&queue))) ||
           FAILED(ngx->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence))) ||
           FAILED(ngx->CreateCommandAllocator(q.Type,IID_PPV_ARGS(&alloc))) ||
           FAILED(ngx->CreateCommandList(0,q.Type,alloc.Get(),nullptr,IID_PPV_ARGS(&list))) ||
           !start(ngx.Get()))return false;
        error=-3;
        if(FAILED(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,
            D3D11_SDK_VERSION,&staging,nullptr,nullptr)))return false;
        D3D11_TEXTURE2D_DESC surface{};
        surface.ArraySize=surface.MipLevels=surface.SampleDesc.Count=1;
        surface.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
        surface.MiscFlags=D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED;
        for(int i=0;i<8;i++) {
            if(mode==1 && i>=3 && i<7)continue;
            surface.Width=i==7?w:width;surface.Height=i==7?h:height;
            surface.Format=i==1 || i==6?DXGI_FORMAT_R32_FLOAT:i==2?DXGI_FORMAT_R16G16_FLOAT:DXGI_FORMAT_R16G16B16A16_FLOAT;
            ComPtr<IDXGIResource1> resource;
            if(FAILED(staging->CreateTexture2D(&surface,nullptr,&source[i])) || FAILED(source[i].As(&resource)) ||
               FAILED(resource->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&textures[i].h)) ||
               FAILED(ngx->OpenSharedHandle(textures[i].h,IID_PPV_ARGS(&shared[i]))))return false;
        }
        const float scale=float(width)/float(w);
        auto quality=width==w && height==h?NVSDK_NGX_PerfQuality_Value_DLAA:
            scale<.42f?NVSDK_NGX_PerfQuality_Value_UltraPerformance:scale<.54f?NVSDK_NGX_PerfQuality_Value_MaxPerf:
            scale<.62f?NVSDK_NGX_PerfQuality_Value_Balanced:NVSDK_NGX_PerfQuality_Value_MaxQuality;
        const int flags=NVSDK_NGX_DLSS_Feature_Flags_IsHDR|NVSDK_NGX_DLSS_Feature_Flags_MVLowRes;
        error=-4;
        if(mode==2) {
            NVSDK_NGX_DLSSD_Create_Params create{};
            create.InWidth=width;create.InHeight=height;create.InTargetWidth=w;create.InTargetHeight=h;
            create.InPerfQualityValue=quality;create.InFeatureCreateFlags=flags;
            create.InRoughnessMode=NVSDK_NGX_DLSS_Roughness_Mode_Packed;
            create.InUseHWDepth=NVSDK_NGX_DLSS_Depth_Type_HW;
            create.InDenoiseMode=NVSDK_NGX_DLSS_Denoise_Mode_DLUnified;
            if(!ok(NGX_D3D12_CREATE_DLSSD_EXT(list.Get(),1,1,&feature,parameters,&create)))return false;
        } else {
            NVSDK_NGX_DLSS_Create_Params create{};
            create.Feature={width,height,w,h,quality};
            create.InFeatureCreateFlags=flags|NVSDK_NGX_DLSS_Feature_Flags_AutoExposure;
            if(!ok(NGX_D3D12_CREATE_DLSS_EXT(list.Get(),1,1,&feature,parameters,&create)))return false;
        }

        if(!feature || !submit())return false;
        for(int i=0;i<8;i++) if(textures[i].h &&
           !DuplicateHandle(GetCurrentProcess(),textures[i].h,target,&reply.textures[i],0,FALSE,DUPLICATE_SAME_ACCESS))return false;
        error=0;
        return true;
    }
    bool evaluate(Request& r) {
        if(FAILED(alloc->Reset()) || FAILED(list->Reset(alloc.Get(),nullptr)))return false;
        transition(true);
        auto common=[&](auto& e) {
            e.pInDepth=shared[1].Get();e.pInMotionVectors=shared[2].Get();
            e.InJitterOffsetX=r.jitterX;e.InJitterOffsetY=r.jitterY;
            e.InRenderSubrectDimensions={width,height};e.InReset=fresh || r.reset>0;
            e.InMVScaleX=1;e.InMVScaleY=1;e.InPreExposure=1;e.InExposureScale=1;
            e.InFrameTimeDeltaInMsec=r.ms;
        };
        if(mode==2) {
            NVSDK_NGX_D3D12_DLSSD_Eval_Params e{};
            common(e);
            e.pInColor=shared[0].Get();e.pInOutput=shared[7].Get();
            e.pInNormals=e.pInRoughness=shared[3].Get();e.pInDiffuseAlbedo=shared[4].Get();e.pInSpecularAlbedo=shared[5].Get();
            e.pInSpecularHitDistance=shared[6].Get();
            e.pInWorldToViewMatrix=r.view;e.pInViewToClipMatrix=r.projection;
            if(!ok(NGX_D3D12_EVALUATE_DLSSD_EXT(list.Get(),feature,parameters,&e)))return false;
        } else {
            NVSDK_NGX_D3D12_DLSS_Eval_Params e{};
            common(e);
            e.Feature.pInColor=shared[0].Get();e.Feature.pInOutput=shared[7].Get();
            if(!ok(NGX_D3D12_EVALUATE_DLSS_EXT(list.Get(),feature,parameters,&e)))return false;
        }
        transition(false);

        fresh=false;
        return submit();
    }
};

// Consume a private snapshot. Never dereference a field of the shared mapping after validation.
static bool valid(const Command& c) {
    const auto& r=c.frame;
    if(!(r.mode==1 || r.mode==2) || c.targetW>4096 || c.targetH>4096 || c.targetW*c.targetH>8847360 ||
       !(r.width>=128 && r.width<=float(c.targetW) && r.height>=72 && r.height<=float(c.targetH)) ||
       r.width!=floorf(r.width) || r.height!=floorf(r.height) || UINT(r.width)*UINT(r.height)>8388608 ||
       !(std::abs(r.jitterX)<=1 && std::abs(r.jitterY)<=1 && r.ms>=1 && r.ms<=250 && (r.reset==0 || r.reset==1)))return false;
    for(float v:r.view)if(!(std::abs(v)<=1e7f))return false;
    for(float v:r.projection)if(!(std::abs(v)<=1e7f))return false;
    return true;
}
struct Worker {
    std::unique_ptr<Session> session;
    UINT generation=0,active=0,opens=0;
    ULONGLONG lastOpen=0;
    __declspec(noinline) Reply handle(Command c,HANDLE target) {
        Reply reply{};reply.status=-1;
        if(c.action==Release && active && active==c.id) {
            active=0;session.reset();reply.status=0;
        } else if(valid(c)) {
            if(c.action==Open) {
                auto now=GetTickCount64();
                if(active || opens>=4096)return reply;
                if(lastOpen && now-lastOpen<100)Sleep(DWORD(100-(now-lastOpen)));
                ++opens;
                lastOpen=GetTickCount64();
                auto next=std::make_unique<Session>();
                if(!next->configure(c,target,reply)) {reply.status=next->error;return reply;}
                session=std::move(next);
                reply.id=active=++generation;
                reply.status=0;
            } else if(c.action==Frame && active && active==c.id && session && session->mode==int(c.frame.mode) &&
                      session->width==UINT(c.frame.width) && session->height==UINT(c.frame.height)) {
                reply.status=session->evaluate(c.frame)?session->mode:-5;
            }
        }
        return reply;
    }
};
}
int wmain(int argc,wchar_t** args) {
    using namespace reconstruction;
    if(argc!=5)return 1;
    SetErrorMode(SEM_FAILCRITICALERRORS|SEM_NOGPFAULTERRORBOX);
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32|LOAD_LIBRARY_SEARCH_APPLICATION_DIR);
    auto arg=[&](int i){return reinterpret_cast<HANDLE>(_wcstoui64(args[i],nullptr,10));};
    auto channel=static_cast<Channel*>(MapViewOfFile(arg(1),FILE_MAP_READ|FILE_MAP_WRITE,0,0,sizeof(Channel)));
    if(!channel)return 2;
    HANDLE events[]={arg(4),arg(2)};
    Worker worker;
    while(WaitForMultipleObjects(2,events,FALSE,INFINITE)==WAIT_OBJECT_0+1) {
        Command command{};
        memcpy(&command,&channel->command,sizeof command);
        Reply out=worker.handle(command,events[0]);
        memcpy(&channel->reply,&out,sizeof out);
        if(!SetEvent(arg(3)))return 3;
    }
    return 0;
}
