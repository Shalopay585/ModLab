#pragma once
#include <wrl/client.h>
#include <memory>
#include <d3d11_4.h>
#include <d3d12.h>
#include <vector>
#include <cmath>
#include <algorithm>
#include "PathKernel.h"
#include <atomic>
#ifdef MODLAB_RTXPT
#include "RTXPTKernel.h"
#endif
using Microsoft::WRL::ComPtr;

// A private D3D12 queue on Unity's adapter. Only the final HDR texture and a
// monotonic fence are shared with D3D11. No mod ever receives a native handle.
struct HardwarePath {
    using Resource=ComPtr<ID3D12Resource>;
    ComPtr<ID3D12Device5> dev;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12GraphicsCommandList4> list;
    ComPtr<ID3D12CommandAllocator> alloc[3];
    ComPtr<ID3D12DescriptorHeap> heap;
    ComPtr<ID3D12RootSignature> root;
    ComPtr<ID3D12PipelineState> pipeline;
    ComPtr<ID3D12PipelineState> rtxpt;
    std::atomic<int> rtxptState{-1};
    ComPtr<ID3D12Fence> fence;
    ComPtr<ID3D11Fence> reader;
    ComPtr<ID3D12CommandQueue> consumerQueue;
    ComPtr<ID3D12Fence> consumerFence;
    ComPtr<ID3D11DeviceContext4> context;
    ComPtr<ID3D11ShaderResourceView> image;
    Resource target,blas,tlas,materials;
    UINT64 serial=0,slots[3]{};
    struct Settings {float vectors[36];UINT width,height,bounces,frame;} frame{};
#ifdef MODLAB_PATH_CHECK
#define check(expr) do {HRESULT status=(expr);if(FAILED(status)){printf("Error at line %d: %s\n",__LINE__,#expr);throw status;}}while(false)
#else
    static void check(HRESULT hr){if(FAILED(hr)) throw hr;}
#endif
    struct Shared {
        HANDLE h=nullptr;
        ~Shared(){if(h)CloseHandle(h);}
    };
    void wait(UINT64 value) {
        if(fence->GetCompletedValue()<value) check(fence->SetEventOnCompletion(value,nullptr));
    }
    ~HardwarePath() {if(fence && serial) fence->SetEventOnCompletion(serial,nullptr);}
    Resource buffer(UINT64 bytes,const void* data=nullptr,bool accel=false) {
        D3D12_HEAP_PROPERTIES h{};
        h.Type=data?D3D12_HEAP_TYPE_UPLOAD:D3D12_HEAP_TYPE_DEFAULT;
        D3D12_RESOURCE_DESC d{};
        d.Dimension=D3D12_RESOURCE_DIMENSION_BUFFER;d.Width=bytes;
        d.Height=1;d.DepthOrArraySize=d.MipLevels=1;d.SampleDesc.Count=1;
        d.Layout=D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        if(!data)d.Flags=D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        Resource r;
        check(dev->CreateCommittedResource(&h,D3D12_HEAP_FLAG_NONE,&d,data?D3D12_RESOURCE_STATE_GENERIC_READ:
            accel?D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE:D3D12_RESOURCE_STATE_UNORDERED_ACCESS,nullptr,IID_PPV_ARGS(&r)));
        if(data){
            void* p;check(r->Map(0,nullptr,&p));memcpy(p,data,size_t(bytes));r->Unmap(0,nullptr);
        }
        return r;
    }
    void submit(){
        check(list->Close());
        ID3D12CommandList* cmds[]={list.Get()};
        queue->ExecuteCommandLists(1,cmds);
        check(queue->Signal(fence.Get(),serial+1));++serial;
    }
    Resource build(D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS input,Resource& temp) {
        D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO sizes{};
        dev->GetRaytracingAccelerationStructurePrebuildInfo(&input,&sizes);
        Resource dest=buffer(sizes.ResultDataMaxSizeInBytes,nullptr,true);
        temp=buffer(sizes.ScratchDataSizeInBytes);
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC desc{};
        desc.Inputs=input;desc.ScratchAccelerationStructureData=temp->GetGPUVirtualAddress();
        desc.DestAccelerationStructureData=dest->GetGPUVirtualAddress();
        list->BuildRaytracingAccelerationStructure(&desc,0,nullptr);
        D3D12_RESOURCE_BARRIER sync{};sync.Type=D3D12_RESOURCE_BARRIER_TYPE_UAV;
        sync.UAV.pResource=dest.Get();list->ResourceBarrier(1,&sync);
        return dest;
    }
    void geometry(const float* nodes,int count){
        std::vector<float> points,data;
        for(int cursor=0;cursor+1<count;) {
            int n=int(nodes[cursor*4+7]);cursor+=2;
            if(n<0||n>4||cursor+n*4>count) throw E_INVALIDARG;
            for(int i=0;i<n;i++,cursor+=4){
                auto a=nodes+4*cursor,b=a+4,c=b+4;
                float x=b[1]*c[2]-b[2]*c[1],y=b[2]*c[0]-b[0]*c[2],z=b[0]*c[1]-b[1]*c[0];
                float len=sqrtf(x*x+y*y+z*z);
                if(!(len>1.e-12f))continue;
                for(int j=0;j<3;j++)for(int k=0;k<3;k++)points.push_back(a[k]+(j?a[j*4+k]:0.f));
                data.insert(data.end(),{x/len,y/len,z/len,0,c[4],c[5],c[6],1});
            }
        }
        if(points.empty())throw E_INVALIDARG;
        auto vertices=buffer(points.size()*sizeof(float),points.data());
        materials=buffer(data.size()*sizeof(float),data.data());
        D3D12_RAYTRACING_GEOMETRY_DESC g{};
        g.Type=D3D12_RAYTRACING_GEOMETRY_TYPE_TRIANGLES;g.Flags=D3D12_RAYTRACING_GEOMETRY_FLAG_OPAQUE;
        g.Triangles.VertexBuffer={vertices->GetGPUVirtualAddress(),12};
        g.Triangles.VertexCount=UINT(points.size()/3);g.Triangles.VertexFormat=DXGI_FORMAT_R32G32B32_FLOAT;
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS spec{};
        spec.Type=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL;
        spec.Flags=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE;
        spec.NumDescs=1;spec.pGeometryDescs=&g;
        Resource a,b;blas=build(spec,a);
        D3D12_RAYTRACING_INSTANCE_DESC instance{};
        instance.Transform[0][0]=instance.Transform[1][1]=instance.Transform[2][2]=1;
        instance.InstanceMask=255;instance.AccelerationStructure=blas->GetGPUVirtualAddress();
        auto instances=buffer(sizeof instance,&instance);
        spec.Type=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL;
        spec.InstanceDescs=instances->GetGPUVirtualAddress();
        tlas=build(spec,b);
        submit();wait(serial);
    }
    void init(ID3D11Device* host,UINT w,UINT h,const float* nodes,int count,int bounces,ID3D12CommandQueue* submission=nullptr){
        frame.width=w;frame.height=h;frame.bounces=UINT(bounces);
        ComPtr<IDXGIDevice> dxgi;
        ComPtr<IDXGIAdapter> adapter;
        check(host->QueryInterface(IID_PPV_ARGS(&dxgi)));check(dxgi->GetAdapter(&adapter));
        check(D3D12CreateDevice(adapter.Get(),D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(&dev)));
        D3D12_FEATURE_DATA_D3D12_OPTIONS5 opt{};
        check(dev->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS5,&opt,sizeof opt));
        if(opt.RaytracingTier<D3D12_RAYTRACING_TIER_1_1)throw E_NOTIMPL;
        D3D12_COMMAND_QUEUE_DESC q{};
        check(dev->CreateCommandQueue(&q,IID_PPV_ARGS(&queue)));
        for(auto& a:alloc)check(dev->CreateCommandAllocator(q.Type,IID_PPV_ARGS(&a)));
        check(dev->CreateCommandList(0,q.Type,alloc[0].Get(),nullptr,IID_PPV_ARGS(&list)));
        ComPtr<ID3D11Device5> consumer;check(host->QueryInterface(IID_PPV_ARGS(&consumer)));
        ComPtr<ID3D11DeviceContext> immediate;host->GetImmediateContext(&immediate);check(immediate.As(&context));
        check(dev->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&fence)));
        Shared f;check(dev->CreateSharedHandle(fence.Get(),nullptr,GENERIC_ALL,nullptr,&f.h));
        if(submission) {
            ComPtr<ID3D12Device> parent;
            check(submission->GetDevice(IID_PPV_ARGS(&parent)));
            check(parent->OpenSharedHandle(f.h,IID_PPV_ARGS(&consumerFence)));
            consumerQueue=submission;
        }else check(consumer->OpenSharedFence(f.h,IID_PPV_ARGS(&reader)));
        D3D11_TEXTURE2D_DESC d{};
        d.Width=w;d.Height=h;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
        d.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
        d.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS|D3D11_BIND_RENDER_TARGET;
        d.MiscFlags=D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED;
        ComPtr<ID3D11Texture2D> surface;
        check(host->CreateTexture2D(&d,nullptr,&surface));
        ComPtr<IDXGIResource1> resource;check(surface.As(&resource));
        Shared tex;check(resource->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&tex.h));
        check(dev->OpenSharedHandle(tex.h,IID_PPV_ARGS(&target)));
        check(host->CreateShaderResourceView(surface.Get(),nullptr,&image));
        D3D12_DESCRIPTOR_HEAP_DESC table{};
        table.NumDescriptors=1;table.Flags=D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE;
        check(dev->CreateDescriptorHeap(&table,IID_PPV_ARGS(&heap)));
        dev->CreateUnorderedAccessView(target.Get(),nullptr,nullptr,heap->GetCPUDescriptorHandleForHeapStart());
        D3D12_DESCRIPTOR_RANGE range{D3D12_DESCRIPTOR_RANGE_TYPE_UAV,1,0,0,0};
        D3D12_ROOT_PARAMETER args[4]{};
        args[0].ParameterType=D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;args[0].Constants.Num32BitValues=40;
        args[1].ParameterType=args[2].ParameterType=D3D12_ROOT_PARAMETER_TYPE_SRV;args[2].Descriptor.ShaderRegister=1;
        args[3].ParameterType=D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;args[3].DescriptorTable={1,&range};
        D3D12_ROOT_SIGNATURE_DESC signature{4,args,0,nullptr,D3D12_ROOT_SIGNATURE_FLAG_NONE};
        ComPtr<ID3DBlob> blob;
        check(D3D12SerializeRootSignature(&signature,D3D_ROOT_SIGNATURE_VERSION_1,&blob,nullptr));
        check(dev->CreateRootSignature(0,blob->GetBufferPointer(),blob->GetBufferSize(),IID_PPV_ARGS(&root)));
        D3D12_COMPUTE_PIPELINE_STATE_DESC pipe{};
        pipe.pRootSignature=root.Get();pipe.CS={PathKernel,sizeof PathKernel};
        check(dev->CreateComputePipelineState(&pipe,IID_PPV_ARGS(&pipeline)));
#ifdef MODLAB_RTXPT
        // A missing optional pipeline must not disable the original DXR kernel.
        pipe.CS={RTXPTKernel,sizeof RTXPTKernel};
        if(SUCCEEDED(dev->CreateComputePipelineState(&pipe,IID_PPV_ARGS(&rtxpt))))rtxptState=0;
#endif
        geometry(nodes,count);
    }
    static std::unique_ptr<HardwarePath> create(ID3D11Device* host,UINT w,UINT h,const float* nodes,int count,int bounces,ID3D12CommandQueue* submission=nullptr){
        try {auto p=std::make_unique<HardwarePath>();p->init(host,w,h,nodes,count,bounces,submission);return p;}
        catch(...) {return {};}
    }
    void render(ID3D11DeviceContext*,const float* state) noexcept {
        try {
            // Retire the last use of this allocator, leave other frames in flight.
            UINT slot=UINT(serial%3);
            wait(slots[slot]);
            if(memcmp(state+4,frame.vectors+4,12) || memcmp(state+8,frame.vectors+8,12) ||
               memcmp(state+12,frame.vectors+12,12) || memcmp(state+24,frame.vectors+24,48) ||
               state[19]!=frame.vectors[19])frame.frame=0;
            memcpy(frame.vectors,state,144);
            // The three unused camera ray w components are set by the trusted
            // view. Legacy packages always supply zero and retain their kernel.
            bool selected=rtxpt && state[27]>=.025f && state[27]<=1 &&
                state[31]>=0 && state[31]<=1 && state[35]>=0 && state[35]<=16;
            check(alloc[slot]->Reset());check(list->Reset(alloc[slot].Get(),selected?rtxpt.Get():pipeline.Get()));
            list->SetComputeRootSignature(root.Get());
            list->SetDescriptorHeaps(1,heap.GetAddressOf());
            list->SetComputeRoot32BitConstants(0,40,&frame,0);
            list->SetComputeRootShaderResourceView(1,tlas->GetGPUVirtualAddress());
            list->SetComputeRootShaderResourceView(2,materials->GetGPUVirtualAddress());
            list->SetComputeRootDescriptorTable(3,heap->GetGPUDescriptorHandleForHeapStart());
            list->Dispatch((frame.width+7)/8,(frame.height+7)/8,1);
            check(queue->Wait(fence.Get(),serial));submit();slots[slot]=serial;
            if(consumerQueue)check(consumerQueue->Wait(consumerFence.Get(),serial));
            else check(context->Wait(reader.Get(),serial));
            ++frame.frame;
            rtxptState=selected?1:rtxpt?0:-1;
        } catch(...) {image.Reset();rtxpt.Reset();rtxptState=-1;}
    }
    void releaseRead(ID3D11DeviceContext*) noexcept {
        // Signal on the actual D3D12 queue, even if the last pass did not
        // sample the texture. An empty 11On12 batch can defer a context signal.
        if(consumerQueue) {
            context->Flush();
            if(SUCCEEDED(consumerQueue->Signal(consumerFence.Get(),serial+1)))++serial;
            else {image.Reset();rtxptState=-1;}
        }else if(SUCCEEDED(context->Signal(reader.Get(),serial+1))) {++serial;context->Flush();}
    }
};
