#pragma once
// The game owns the D3D12 device and direct queue. The signed SM5 programs run
// on a single translation device so their bytecode, resource limits and GPU1 ABI
// stay identical. No native pointer or queue is passed to a mod.
#include <d3d11on12.h>
#include <dxgi1_6.h>
#include "IUnityInterface.h"
#include "IUnityGraphics.h"
#include "IUnityGraphicsD3D12.h"

namespace modlab12 {
using Microsoft::WRL::ComPtr;
static IUnityInterfaces* interfaces;
static IUnityGraphics* graphics;
static IUnityGraphicsD3D12v8* unity;
static int eventBase;
struct Device {
    ComPtr<ID3D12CommandQueue> submission;
    ComPtr<ID3D11Device> api;
    ComPtr<ID3D11On12Device> interop;
    ComPtr<ID3D11DeviceContext> context;
    bool open(ID3D12Device* device,ID3D12CommandQueue* queue) {
        if(!device || !queue || queue->GetDesc().Type!=D3D12_COMMAND_LIST_TYPE_DIRECT)return false;
        IUnknown* queues[]={queue};
        submission=queue;
        return SUCCEEDED(D3D11On12CreateDevice(device,D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,
            queues,1,0,&api,&context,nullptr)) && SUCCEEDED(api.As(&interop));
    }
};
static std::shared_ptr<Device> current;
static void UNITY_INTERFACE_API deviceEvent(UnityGfxDeviceEventType type) {
    if(type==kUnityGfxDeviceEventShutdown || type==kUnityGfxDeviceEventBeforeReset) {
        std::atomic_store(&current,std::shared_ptr<Device>{});
        unity=nullptr;
        return;
    }
    if(graphics->GetRenderer()!=kUnityGfxRendererD3D12)return;
    unity=interfaces->Get<IUnityGraphicsD3D12v8>();
    if(!unity)return;
    try {
        auto device=std::make_shared<Device>();
        if(!device->open(unity->GetDevice(),unity->GetCommandQueue()))return;
        // Declare states on the recording thread before Unity flushes. Use
        // the submission-thread callback exclusively for the shared queue.
        UnityD3D12PluginEventConfig prepare{kUnityD3D12GraphicsQueueAccess_DontCare,0,false};
        UnityD3D12PluginEventConfig submit{kUnityD3D12GraphicsQueueAccess_Allow,
            kUnityD3D12EventConfigFlag_FlushCommandBuffers | kUnityD3D12EventConfigFlag_SyncWorkerThreads,false};
        unity->ConfigureEvent(eventBase,&prepare);
        unity->ConfigureEvent(eventBase+1,&submit);
        std::atomic_store(&current,device);
    }catch(...){}
}

struct Textures {
    std::shared_ptr<Device> owner;
    ComPtr<ID3D12Resource> native[6];
    ComPtr<ID3D11Resource> wrapped[6];
    ID3D11Resource* maps[6]{};
    D3D12_RESOURCE_STATES states[6]{};
    UINT count=0;
    bool init(ID3D11Resource** input,bool screen) {
        owner=std::atomic_load(&current);
        if(!owner) {
            // Never invoke a D3D11 vtable on a D3D12 pointer after failed init.
            ComPtr<ID3D11Resource> probe;
            return SUCCEEDED(input[0]->QueryInterface(IID_PPV_ARGS(&probe)));
        }
        count=screen?(input[3]?4u:3u):6u;
        for(UINT i=0;i<count;i++) {
            if(!input[i] || FAILED(input[i]->QueryInterface(IID_PPV_ARGS(&native[i]))))return false;
            bool target=screen?i==2:i>0;
            D3D11_RESOURCE_FLAGS flags{};
            flags.BindFlags=target?D3D11_BIND_RENDER_TARGET:D3D11_BIND_SHADER_RESOURCE;
            states[i]=target?D3D12_RESOURCE_STATE_RENDER_TARGET:
                D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE|D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
            if(FAILED(owner->interop->CreateWrappedResource(native[i].Get(),&flags,states[i],states[i],
                    IID_PPV_ARGS(&wrapped[i]))))return false;
            maps[i]=wrapped[i].Get();
        }
        return true;
    }
    void prepare() const {
        if(unity && owner==std::atomic_load(&current))
            for(UINT i=0;i<count;i++)unity->RequestResourceState(native[i].Get(),states[i]);
    }
    struct Access {
        Textures& t;
        explicit Access(Textures& input):t(input) {
            if(t.owner)t.owner->interop->AcquireWrappedResources(t.maps,t.count);
        }
        ~Access() {
            if(!t.owner)return;
            t.owner->interop->ReleaseWrappedResources(t.maps,t.count);
            t.owner->context->Flush();
        }
    };
};
}
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* api) {
    using namespace modlab12;
    interfaces=api;
    graphics=api->Get<IUnityGraphics>();
    eventBase=graphics->ReserveEventIDRange(2);
    graphics->RegisterDeviceEventCallback(deviceEvent);
    deviceEvent(kUnityGfxDeviceEventInitialize);
}
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() {
    modlab12::graphics->UnregisterDeviceEventCallback(modlab12::deviceEvent);
    modlab12::deviceEvent(kUnityGfxDeviceEventShutdown);
}
extern "C" __declspec(dllexport) int SubmissionEvent() {
    return std::atomic_load(&modlab12::current)?modlab12::eventBase+1:0;
}
