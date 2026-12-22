#pragma once
#include <array>
#include <vector>
#include <cmath>
#include <cstring>

// Only the trusted compiler can emit an RTX2 scene. There is no live scene
// enumeration, external resource access or author-controlled root signature.
struct RtxScene {
    template<class T>using Ptr=Microsoft::WRL::ComPtr<T>;
    using Resource=Ptr<ID3D12Resource>;
    struct V {float x,y,z,w;
        V operator+(V v)const{return {x+v.x,y+v.y,z+v.z,0};}
    };
    struct Face {V a,b,c,shape;};
    struct Shape {V a,b;};
    struct Mesh {
        std::vector<Face> faces;
        void tri(V a,V b,V c,float id,V shape={}){
            a.w=id;faces.push_back({a,b,c,shape});
        }
        void append(Shape s){
            V a=s.a,b=s.b;float tag=b.w;
            if(a.w==1){
                V p[8]{};
                for(int i=0;i<8;i++)p[i]={i&1?b.x:a.x,i&2?b.y:a.y,i&4?b.z:a.z,0};
                auto quad=[&](int i,int j,int k,int l){tri(p[i],p[j],p[k],tag);tri(p[k],p[l],p[i],tag);};
                quad(0,2,3,1);quad(4,5,7,6);quad(0,4,6,2);quad(1,3,7,5);quad(0,1,5,4);quad(2,6,7,3);
            }else{
                constexpr int steps=96,rings=48;
                constexpr float pi=3.141592654f;
                auto arc=[&](int i,float radius,float y){
                    float angle=2*pi*float(i%steps)/steps;
                    return a+V{radius*std::cos(angle),y,radius*std::sin(angle),0};
                };
                auto sphere=[&](int i,int j){
                    float lat=pi*(float(j)/rings-.5f);
                    return arc(i,j==0 || j==rings?0:b.x*std::cos(lat),b.x*std::sin(lat));
                };
                for(int i=0;i<steps;i++){
                    if(a.w==2){
                        V center={a.x,a.y,a.z,1};
                        for(int j=0;j<rings;j++){
                            V lo=sphere(i,j),hi=sphere(i,j+1),right=sphere(i+1,j),corner=sphere(i+1,j+1);
                            if(j>0)tri(lo,hi,right,tag,center);
                            if(j+1<rings)tri(hi,corner,right,tag,center);
                        }
                    }else{
                        V center={a.x,a.y,a.z,2};
                        V lo=arc(i,b.x,0),hi=arc(i,b.x,b.y),right=arc(i+1,b.x,0),corner=arc(i+1,b.x,b.y);
                        tri(lo,hi,right,tag,center);tri(hi,corner,right,tag,center);
                        tri(a,lo,right,tag);tri(a+V{0,b.y,0,0},corner,hi,tag);
                    }
                }
            }
        }
    };
    static void require(bool value){if(!value)throw E_INVALIDARG;}
    static void check(HRESULT hr){if(FAILED(hr))throw hr;}
    static constexpr UINT entries=524288;
    UINT capacity=0,lights=0,increment=0;
    Ptr<ID3D12Device5> dev;
    Ptr<ID3D12CommandQueue> queue;
    Ptr<ID3D11On12Device> interop;
    Ptr<ID3D11DeviceContext> immediate;
    Ptr<ID3D12DescriptorHeap> heap;
    Ptr<ID3D12RootSignature> root;
    Ptr<ID3D12PipelineState> state;
    Ptr<ID3D12Fence> fence;
    Ptr<ID3D12GraphicsCommandList4> list;
    Ptr<ID3D12CommandAllocator> alloc[3];
    Resource upload[3],faces,blas,tlas;
    Resource resources[14];
    std::vector<Resource> setup;
    Ptr<ID3D11Resource> wrapped[7];
    ID3D11Resource* shared[7]{};
    Ptr<ID3D11Buffer> feedback;
    UINT64 serial=0;
    UINT mode=0,width=0,height=0;
    float epoch=-1;
    struct Access{
        RtxScene* scene=nullptr;
        ~Access(){
            if(scene){
                scene->interop->ReleaseWrappedResources(scene->shared,7);
                scene->immediate->Flush();
            }
        }
    };
    ~RtxScene(){if(serial && fence && fence->GetCompletedValue()<serial)fence->SetEventOnCompletion(serial,nullptr);}
    Resource allocate(D3D12_RESOURCE_DESC d,bool cpu=false,bool accel=false){
        D3D12_HEAP_PROPERTIES props{};
        props.Type=cpu?D3D12_HEAP_TYPE_UPLOAD:D3D12_HEAP_TYPE_DEFAULT;
        Resource r;
        check(dev->CreateCommittedResource(&props,D3D12_HEAP_FLAG_NONE,&d,cpu?D3D12_RESOURCE_STATE_GENERIC_READ:
            accel?D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE:D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
            nullptr,IID_PPV_ARGS(&r)));
        return r;
    }
    static void write(ID3D12Resource* r,const void* src,size_t size){
        void* ptr=nullptr;check(r->Map(0,nullptr,&ptr));memcpy(ptr,src,size);r->Unmap(0,nullptr);
    }
    Resource buffer(UINT64 bytes,const void* initial=nullptr,bool accel=false){
        D3D12_RESOURCE_DESC d{};
        d.Dimension=D3D12_RESOURCE_DIMENSION_BUFFER;d.Width=bytes;d.Height=1;d.DepthOrArraySize=1;d.MipLevels=1;
        d.SampleDesc.Count=1;d.Layout=D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        if(!initial)d.Flags=D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        auto r=allocate(d,initial!=nullptr,accel);
        if(initial)write(r.Get(),initial,size_t(bytes));
        return r;
    }
    void barrier(){
        D3D12_RESOURCE_BARRIER b{};b.Type=D3D12_RESOURCE_BARRIER_TYPE_UAV;
        list->ResourceBarrier(1,&b);
    }
    Resource build(D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS data){
        D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO info{};
        dev->GetRaytracingAccelerationStructurePrebuildInfo(&data,&info);
        require(info.ResultDataMaxSizeInBytes && info.ResultDataMaxSizeInBytes<=32ull*1024*1024 && info.ScratchDataSizeInBytes<=32ull*1024*1024);
        Resource result=buffer(info.ResultDataMaxSizeInBytes,nullptr,true);
        setup.push_back(buffer(info.ScratchDataSizeInBytes));
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC desc{};
        desc.Inputs=data;desc.DestAccelerationStructureData=result->GetGPUVirtualAddress();
        desc.ScratchAccelerationStructureData=setup.back()->GetGPUVirtualAddress();
        list->BuildRaytracingAccelerationStructure(&desc,0,nullptr);
        barrier();return result;
    }
    void geometry(const Mesh& mesh){
        std::vector<V> points;
        for(auto& f:mesh.faces)points.insert(points.end(),{f.a,f.b,f.c});
        faces=buffer(mesh.faces.size()*sizeof(Face),mesh.faces.data());
        setup.push_back(buffer(points.size()*sizeof(V),points.data()));
        D3D12_RAYTRACING_GEOMETRY_DESC g{};
        g.Type=D3D12_RAYTRACING_GEOMETRY_TYPE_TRIANGLES;g.Flags=D3D12_RAYTRACING_GEOMETRY_FLAG_OPAQUE;
        g.Triangles.VertexBuffer={setup.back()->GetGPUVirtualAddress(),sizeof(V)};
        g.Triangles.VertexFormat=DXGI_FORMAT_R32G32B32_FLOAT;g.Triangles.VertexCount=UINT(points.size());
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS in{};
        in.Type=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL;
        in.Flags=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE;
        in.NumDescs=1;in.pGeometryDescs=&g;
        blas=build(in);
        D3D12_RAYTRACING_INSTANCE_DESC instance{};
        instance.Transform[0][0]=instance.Transform[1][1]=instance.Transform[2][2]=1;
        instance.InstanceMask=255;instance.AccelerationStructure=blas->GetGPUVirtualAddress();
        setup.push_back(buffer(sizeof instance,&instance));
        in.Type=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL;
        in.InstanceDescs=setup.back()->GetGPUVirtualAddress();
        tlas=build(in);
    }
    void uav(UINT slot,UINT count,UINT stride,const int* dims=nullptr,DXGI_FORMAT fmt=DXGI_FORMAT_UNKNOWN){
        D3D12_UNORDERED_ACCESS_VIEW_DESC view{};
        if(stride){
            resources[slot]=buffer(UINT64(count)*stride);
            view.ViewDimension=D3D12_UAV_DIMENSION_BUFFER;
            view.Buffer.NumElements=count;view.Buffer.StructureByteStride=stride;
        }else{
            D3D12_RESOURCE_DESC d{};
            d.Dimension=dims?D3D12_RESOURCE_DIMENSION_TEXTURE3D:D3D12_RESOURCE_DIMENSION_TEXTURE2D;
            d.Width=2048;d.Height=dims?UINT(dims[1]):capacity/2048;
            d.DepthOrArraySize=dims?UINT16(dims[2]):1;d.MipLevels=1;d.Format=fmt;
            d.SampleDesc.Count=1;d.Flags=D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            resources[slot]=allocate(d);view.Format=fmt;
            view.ViewDimension=dims?D3D12_UAV_DIMENSION_TEXTURE3D:D3D12_UAV_DIMENSION_TEXTURE2D;
            if(dims)view.Texture3D.WSize=d.DepthOrArraySize;
        }
        auto cpu=heap->GetCPUDescriptorHandleForHeapStart();cpu.ptr+=SIZE_T(increment)*slot;
        dev->CreateUnorderedAccessView(resources[slot].Get(),nullptr,&view,cpu);
    }
    void init(modlab12::Device& host,const BYTE* bytes,UINT length,const int* dims,
        Ptr<ID3D11ShaderResourceView>& field,Ptr<ID3D11ShaderResourceView>* channels){
        require(dims[0]==2048 && dims[1]>=1 && dims[1]<=64 && dims[2]>=1 && dims[2]<=64 && dims[3]==2);
        require(dims[2]==1 || dims[1]==64); // mlCoord advances slices at row 64.
        capacity=2048u*UINT(dims[1])*UINT(dims[2]);
        UINT header[4];memcpy(header,bytes,sizeof header);
        const UINT count=header[1];lights=header[2];
        require(count && count<=64 && lights && lights<=32 && header[3]>=32 && UINT64(16)+sizeof(Shape)*count+header[3]==length);
        Mesh mesh;int spheres=0;
        for(UINT i=0;i<count;i++){
            Shape s;memcpy(&s,bytes+16+i*sizeof s,sizeof s);
            require(s.a.w==1 || s.a.w==2 || s.a.w==3);
            if(s.a.w==2)require(++spheres<=12);
            mesh.append(s);
        }
        require(!mesh.faces.empty() && mesh.faces.size()<=131072);
        queue=host.submission;interop=host.interop;immediate=host.context;
        check(queue->GetDevice(IID_PPV_ARGS(&dev)));
        D3D12_FEATURE_DATA_D3D12_OPTIONS5 dxr{};
        check(dev->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS5,&dxr,sizeof dxr));
        require(dxr.RaytracingTier>=D3D12_RAYTRACING_TIER_1_1);
        check(dev->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence)));
        for(UINT i=0;i<3;i++){
            check(dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT,IID_PPV_ARGS(&alloc[i])));
            float blank[128]{};upload[i]=buffer(sizeof blank,blank);
        }
        check(dev->CreateCommandList(0,D3D12_COMMAND_LIST_TYPE_DIRECT,alloc[0].Get(),nullptr,IID_PPV_ARGS(&list)));
        geometry(mesh);
        D3D12_ROOT_PARAMETER params[5]{};
        params[0].ParameterType=D3D12_ROOT_PARAMETER_TYPE_CBV;
        params[1].ParameterType=D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        params[1].Constants={1,0,8};
        params[2].ParameterType=params[3].ParameterType=D3D12_ROOT_PARAMETER_TYPE_SRV;
        params[3].Descriptor.ShaderRegister=1;
        D3D12_DESCRIPTOR_RANGE range={D3D12_DESCRIPTOR_RANGE_TYPE_UAV,14,0,0,0};
        params[4].ParameterType=D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        params[4].DescriptorTable={1,&range};
        D3D12_ROOT_SIGNATURE_DESC rootDesc{};rootDesc.NumParameters=5;rootDesc.pParameters=params;
        Ptr<ID3DBlob> binary;
        check(D3D12SerializeRootSignature(&rootDesc,D3D_ROOT_SIGNATURE_VERSION_1,&binary,nullptr));
        check(dev->CreateRootSignature(0,binary->GetBufferPointer(),binary->GetBufferSize(),IID_PPV_ARGS(&root)));
        D3D12_COMPUTE_PIPELINE_STATE_DESC pipeline{};
        pipeline.pRootSignature=root.Get();pipeline.CS={bytes+16+sizeof(Shape)*count,header[3]};
        check(dev->CreateComputePipelineState(&pipeline,IID_PPV_ARGS(&state)));
        D3D12_DESCRIPTOR_HEAP_DESC hd{};
        hd.Type=D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;hd.NumDescriptors=14;hd.Flags=D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE;
        check(dev->CreateDescriptorHeap(&hd,IID_PPV_ARGS(&heap)));
        increment=dev->GetDescriptorHandleIncrementSize(hd.Type);
        for(UINT i=0;i<6;i++)uav(i,0,0,dims,DXGI_FORMAT_R16G16B16A16_FLOAT);
        uav(6,64,4);uav(7,entries,8);uav(8,entries,16);uav(9,entries,16);
        uav(10,0,0,nullptr,DXGI_FORMAT_R32_FLOAT);uav(11,0,0,nullptr,DXGI_FORMAT_R32_UINT);
        uav(12,(capacity/64+256)*32,4);uav(13,capacity*2,80);
        for(UINT i=0;i<7;i++){
            D3D11_RESOURCE_FLAGS flags{};flags.BindFlags=i<6?D3D11_BIND_SHADER_RESOURCE:0;
            check(interop->CreateWrappedResource(resources[i].Get(),&flags,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,IID_PPV_ARGS(&wrapped[i])));
            shared[i]=wrapped[i].Get();
            if(i<6)check(host.api->CreateShaderResourceView(shared[i],nullptr,(i?channels[i-1]:field).GetAddressOf()));
            else check(wrapped[i].As(&feedback));
        }
    }
    void render(const float* p,float requested,Access& access){
        require(requested==0 || requested==1 || requested==2);
        const UINT modeNow=UINT(requested);
        // The sixteen signed field parameters start at float4 slot 11 (p[44]).
        require(p[56]>=1 && p[56]<=4096 && p[57]>=1 && p[57]<=4096);
        const UINT w=UINT(p[56]),h=UINT(p[57]);
        require(UINT64(w)*h<=capacity && w==p[56] && h==p[57] &&
            UINT64((w+15)/16)*((h+15)/16)<=capacity/64+256);
        const bool reset=!serial || width!=w || height!=h || mode!=modeNow || epoch!=p[20];
        UINT slot=UINT(serial%3);
        if(serial){
            if(serial>=3 && fence->GetCompletedValue()<serial-2)check(fence->SetEventOnCompletion(serial-2,nullptr));
            if(fence->GetCompletedValue()>=1)setup.clear();
            check(alloc[slot]->Reset());check(list->Reset(alloc[slot].Get(),state.Get()));
        }else{
            interop->ReleaseWrappedResources(shared,7);immediate->Flush();
            list->SetPipelineState(state.Get());
        }
        width=w;height=h;mode=modeNow;epoch=p[20];
        write(upload[slot].Get(),p,27*16);
        list->SetComputeRootSignature(root.Get());
        list->SetDescriptorHeaps(1,heap.GetAddressOf());
        list->SetComputeRootConstantBufferView(0,upload[slot]->GetGPUVirtualAddress());
        list->SetComputeRootShaderResourceView(2,tlas->GetGPUVirtualAddress());
        list->SetComputeRootShaderResourceView(3,faces->GetGPUVirtualAddress());
        list->SetComputeRootDescriptorTable(4,heap->GetGPUDescriptorHandleForHeapStart());
        auto run=[&](UINT stage,UINT x,UINT y){
            UINT args[]={stage,UINT(serial),mode,reset?1u:0u,lights,capacity,w,h};
            list->SetComputeRoot32BitConstants(1,8,args,0);
            list->Dispatch(x,y,1);barrier();
        };
        run(0,reset?entries/64:1,1);
        run(1,(w+15)/16,(h+15)/16);
        if(p[104]>.5f){
            run(2,(w+31)/32,(h+31)/32);
            run(3,entries/64,1);
        }
        run(4,(w+7)/8,(h+7)/8);
        check(list->Close());
        ID3D12CommandList* commands[]={list.Get()};
        queue->ExecuteCommandLists(1,commands);
        check(queue->Signal(fence.Get(),serial+1));serial++;
        interop->AcquireWrappedResources(shared,7);access.scene=this;
    }
};
