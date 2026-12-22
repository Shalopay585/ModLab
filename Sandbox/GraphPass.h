#pragma once
#include <vector>
#include <utility>
#include <cmath>
#include "GraphArgs.h"

// GPU1 has a private address space per pass. Nothing in a packet names a
// native handle. The command list runs on a fresh D3D11 deferred context.
struct GraphPass {
    template<class T> using Ptr=Microsoft::WRL::ComPtr<T>;
    struct Resource {
        UINT kind=0,stride=0,x=0,y=0,z=0;
        Ptr<ID3D11Buffer> buffer;
        Ptr<ID3D11ShaderResourceView> srv;
        Ptr<ID3D11UnorderedAccessView> uav;
        Ptr<ID3D11RenderTargetView> rtv;
        void clear(ID3D11DeviceContext* ctx,float value=0) {
            if(kind>=3) {
                float v[]={value,value,value,value};
                ctx->ClearUnorderedAccessViewFloat(uav.Get(),v);
            } else {
                const UINT zero[4]{};
                if(kind) {
                    ctx->CSSetUnorderedAccessViews(0,1,uav.GetAddressOf(),zero);
                    ID3D11UnorderedAccessView* none=nullptr;
                    ctx->CSSetUnorderedAccessViews(0,1,&none,nullptr);
                }
                ctx->ClearUnorderedAccessViewUint(uav.Get(),zero);
            }
        }
        bool allocate(ID3D11Device* dev,UINT64& bytes) {
            if(!x || !y || !z || kind>4)return false;
            constexpr UINT bindings=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
            if(kind<3) {
                if(!stride || stride%4 || stride>2048 || y!=1 || z!=1 || UINT64(stride)*x>1073741824)return false;
                D3D11_BUFFER_DESC b{};
                b.ByteWidth=stride*x;b.StructureByteStride=stride;b.BindFlags=bindings;
                b.MiscFlags=D3D11_RESOURCE_MISC_BUFFER_STRUCTURED;
                D3D11_UNORDERED_ACCESS_VIEW_DESC u{};
                u.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;u.Buffer.NumElements=x;
                u.Buffer.Flags=kind==1?D3D11_BUFFER_UAV_FLAG_APPEND:kind==2?D3D11_BUFFER_UAV_FLAG_COUNTER:0;
                bytes+=b.ByteWidth;
                return bytes<=4294967296ull && SUCCEEDED(dev->CreateBuffer(&b,nullptr,&buffer)) &&
                    SUCCEEDED(dev->CreateShaderResourceView(buffer.Get(),nullptr,&srv)) &&
                    SUCCEEDED(dev->CreateUnorderedAccessView(buffer.Get(),&u,&uav));
            }
            if(!stride || stride>6 || x>16384 || y>16384 || z>2048)return false;
            const DXGI_FORMAT formats[]={DXGI_FORMAT_UNKNOWN,DXGI_FORMAT_R32_FLOAT,DXGI_FORMAT_R32G32_FLOAT,
                DXGI_FORMAT_R32G32B32A32_FLOAT,DXGI_FORMAT_R16_FLOAT,DXGI_FORMAT_R16G16_FLOAT,DXGI_FORMAT_R16G16B16A16_FLOAT};
            const UINT sizes[]={0,4,8,16,2,4,8};
            bytes+=UINT64(x)*y*z*sizes[stride];
            if(bytes>4294967296ull)return false;
            if(kind==3) {
                D3D11_TEXTURE2D_DESC d{};
                d.Width=x;d.Height=y;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
                d.Format=formats[stride];d.BindFlags=bindings|D3D11_BIND_RENDER_TARGET;
                Ptr<ID3D11Texture2D> t;
                return z==1 && SUCCEEDED(dev->CreateTexture2D(&d,nullptr,&t)) &&
                    SUCCEEDED(dev->CreateShaderResourceView(t.Get(),nullptr,&srv)) &&
                    SUCCEEDED(dev->CreateRenderTargetView(t.Get(),nullptr,&rtv)) &&
                    SUCCEEDED(dev->CreateUnorderedAccessView(t.Get(),nullptr,&uav));
            }
            D3D11_TEXTURE3D_DESC d{};
            d.Width=x;d.Height=y;d.Depth=z;d.MipLevels=1;d.Format=formats[stride];d.BindFlags=bindings;
            Ptr<ID3D11Texture3D> t;
            return x<=2048 && y<=2048 && SUCCEEDED(dev->CreateTexture3D(&d,nullptr,&t)) &&
                SUCCEEDED(dev->CreateShaderResourceView(t.Get(),nullptr,&srv)) &&
                SUCCEEDED(dev->CreateUnorderedAccessView(t.Get(),nullptr,&uav));
        }
    };
    struct Command {
        UINT stage,op,x,y,z,mode,arg,condition,n,m;
        UINT read[16]{},write[8]{},width=0,height=0;
        Ptr<ID3D11ComputeShader> cs;
        Ptr<ID3D11VertexShader> vs;
        Ptr<ID3D11PixelShader> ps;
        Ptr<ID3D11Buffer> limits;
    };
    std::vector<Resource> resources;
    std::vector<Command> commands;
    Ptr<ID3D11BlendState> blends[5];
    Ptr<ID3D11ComputeShader> clamp;
    Ptr<ID3D11Buffer> args;
    Ptr<ID3D11UnorderedAccessView> argsView;
    UINT ticks=0;
    UINT64 bytes=0;
    bool create(ID3D11Device* dev,const BYTE* data,UINT length,const int* dims,UINT w,UINT h) {
        if(length<12 || !dims || dims[4])return false;
        UINT64 total=2;
        for(int i=0;i<3;++i) {
            if(dims[i]<1 || dims[i]>2048)return false;
            total*=UINT(dims[i]);
        }
        if(total>16777216)return false;
        UINT cursor=4;
        auto word=[&]() {
            if(cursor>length-4)throw 1;
            UINT v;memcpy(&v,data+cursor,4);cursor+=4;return v;
        };
        auto dim=[&]() {
            UINT d=word(),k=d>>24,div=d&0xffffff;
            if(!div || k>3)throw 1;
            UINT a[]={0,UINT(total),w,h};
            return k?(a[k]+div-1)/div:div;
        };
        UINT nr=word(),nc=word();
        if(nr>64 || !nc || nc>128)return false;
        resources.resize(nr);
        for(auto& r:resources) {
            r.kind=word();r.stride=word();r.x=dim();r.y=dim();r.z=dim();
            if(!r.allocate(dev,bytes))return false;
        }
        commands.resize(nc);
        bool present=false;
        for(auto& c:commands) {
            c.stage=word();c.op=word();c.x=dim();c.y=dim();c.z=dim();
            c.mode=word();c.arg=word();c.condition=word();c.n=word();c.m=word();
            if(c.stage>2 || c.op>4 || c.n>16 || c.m<1 || c.m>8 || c.condition>64)return false;
            if(c.stage==1)ticks++;
            for(UINT i=0;i<c.n;i++) {
                UINT id=c.read[i]=word();
                if(id>=nr && (id<64 || id>66))return false;
            }
            for(UINT i=0;i<c.m;i++) {
                UINT id=c.write[i]=word();
                for(UINT j=0;j<i;j++)if(id==c.write[j])return false;
                for(UINT j=0;j<c.n;j++)if(id==c.read[j])return false;
                if(id==c.arg)return false;
                if(c.op==1) {
                    if(id==68) {
                        if(c.stage!=2 || c.mode || c.condition || present)return false;
                        present=true;
                    } else if(id>=nr || resources[id].kind!=3)return false;
                    UINT width=id==68?w:resources[id].x,height=id==68?h:resources[id].y;
                    if(i && (c.width!=width || c.height!=height))return false;
                    c.width=width;c.height=height;
                } else if(id>=nr && !(c.op==0 && id==67))return false;
            }
            if(c.op>=2) {
                if(c.n || c.m!=(c.op==2?1u:2u) || c.arg!=UINT_MAX)return false;
                auto& a=resources[c.write[0]];
                if(c.op==2) {
                    float v;memcpy(&v,&c.mode,4);
                    if(!std::isfinite(v) || (a.kind<3 && v!=0))return false;
                } else {
                    auto& b=resources[c.write[1]];
                    if(c.op==3 && (a.kind!=b.kind || a.x!=b.x || a.y!=b.y || a.z!=b.z || a.stride!=b.stride))return false;
                    if(c.op==4 && ((a.kind!=1 && a.kind!=2) || b.kind || b.stride!=4))return false;
                }
                continue;
            }
            if(!c.op) {
                if(c.arg==UINT_MAX && (c.x>65535 || c.y>65535 || c.z>65535 || UINT64(c.x)*c.y*c.z>16777216))return false;
            } else if(c.mode>4 || UINT64(c.x)*c.y>268435456)return false;
            if(c.arg!=UINT_MAX) {
                if(c.arg>=nr || resources[c.arg].kind || resources[c.arg].stride!=4 ||
                    (!c.op && (c.x>1024 || c.z!=1 || c.y>65535*c.x)))return false;
                UINT limits[]={c.x,c.y,c.z,c.op};
                D3D11_BUFFER_DESC d{};
                d.ByteWidth=16;d.Usage=D3D11_USAGE_IMMUTABLE;d.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
                D3D11_SUBRESOURCE_DATA init{limits,0,0};
                if(FAILED(dev->CreateBuffer(&d,&init,&c.limits)))return false;
                if(!args) {
                    d.Usage=D3D11_USAGE_DEFAULT;d.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
                    d.MiscFlags=D3D11_RESOURCE_MISC_DRAWINDIRECT_ARGS;
                    D3D11_UNORDERED_ACCESS_VIEW_DESC u{};u.Format=DXGI_FORMAT_R32_UINT;
                    u.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;u.Buffer.NumElements=4;
                    if(FAILED(dev->CreateBuffer(&d,nullptr,&args)) || FAILED(dev->CreateUnorderedAccessView(args.Get(),&u,&argsView)) ||
                        FAILED(dev->CreateComputeShader(BuildGraphArgs,sizeof BuildGraphArgs,nullptr,&clamp)))return false;
                }
            }
            for(UINT j=0;j<=c.op;j++) {
                UINT len=word();
                if(len<32 || len>length-cursor || memcmp(data+cursor,"DXBC",4))return false;
                HRESULT hr=!c.op?dev->CreateComputeShader(data+cursor,len,nullptr,&c.cs):
                    !j?dev->CreateVertexShader(data+cursor,len,nullptr,&c.vs):dev->CreatePixelShader(data+cursor,len,nullptr,&c.ps);
                if(FAILED(hr))return false;
                cursor+=len;
            }
        }
        if(cursor!=length || ticks>UINT(dims[3]) || !present)return false;
        for(UINT i=1;i<5;i++) {
            D3D11_BLEND_DESC desc{};
            auto& b=desc.RenderTarget[0];
            b.BlendEnable=TRUE;
            b.BlendOp=b.BlendOpAlpha=i==2?D3D11_BLEND_OP_MIN:i==3?D3D11_BLEND_OP_MAX:D3D11_BLEND_OP_ADD;
            b.SrcBlend=i==4?D3D11_BLEND_SRC_ALPHA:D3D11_BLEND_ONE;
            b.SrcBlendAlpha=D3D11_BLEND_ONE;
            b.DestBlend=b.DestBlendAlpha=i==4?D3D11_BLEND_INV_SRC_ALPHA:D3D11_BLEND_ONE;
            b.RenderTargetWriteMask=D3D11_COLOR_WRITE_ENABLE_ALL;
            if(FAILED(dev->CreateBlendState(&desc,&blends[i])))return false;
        }
        return true;
    }
    bool run(ID3D11DeviceContext* ctx,ID3D11Buffer* params,FieldTelemetry& telemetry,const float* input,bool first,
        ID3D11ShaderResourceView* scene,ID3D11ShaderResourceView* rays,ID3D11ShaderResourceView* tree,
        ID3D11RenderTargetView* target,ID3D11SamplerState* sampler) {
        ID3D11ShaderResourceView* external[]={scene,rays,tree};
        ID3D11ShaderResourceView* emptyRead[16]{};
        ID3D11UnorderedAccessView* emptyWrite[8]{};
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->CSSetSamplers(0,1,&sampler);ctx->PSSetSamplers(0,1,&sampler);ctx->VSSetSamplers(0,1,&sampler);
        ctx->CSSetConstantBuffers(0,1,&params);ctx->VSSetConstantBuffers(0,1,&params);ctx->PSSetConstantBuffers(0,1,&params);
        if(first)for(auto& r:resources)r.clear(ctx);
        const UINT steps=UINT(input[41]);
        for(UINT pass=first?0:1;pass<=steps+1;pass++) {
            UINT stage=pass==0?0:pass<=steps?1:2;
            if(stage==2)telemetry.middle(ctx);
            D3D11_MAPPED_SUBRESOURCE map{};
            if(FAILED(ctx->Map(params,0,D3D11_MAP_WRITE_DISCARD,0,&map)))return false;
            auto frame=static_cast<float*>(map.pData);
            memcpy(frame,input,108*sizeof(float));
            frame[7]=frame[43];frame[11]=float(stage);frame[15]=first?1.f:0.f;frame[40]=pass?float(pass-1):0.f;
            ctx->Unmap(params,0);
            for(auto& c:commands) {
                if(c.stage!=stage || (c.condition && input[43+c.condition]<=0))continue;
                if(c.op==2) {
                    float v;memcpy(&v,&c.mode,4);resources[c.write[0]].clear(ctx,v);continue;
                }
                if(c.op==3) {std::swap(resources[c.write[0]],resources[c.write[1]]);continue;}
                if(c.op==4) {
                    ctx->CopyStructureCount(resources[c.write[1]].buffer.Get(),0,resources[c.write[0]].uav.Get());continue;
                }
                if(c.limits) {
                    ctx->CSSetShader(clamp.Get(),nullptr,0);
                    ctx->CSSetConstantBuffers(1,1,c.limits.GetAddressOf());
                    ctx->CSSetShaderResources(0,1,resources[c.arg].srv.GetAddressOf());
                    ctx->CSSetUnorderedAccessViews(0,1,argsView.GetAddressOf(),nullptr);
                    ctx->Dispatch(1,1,1);
                    ctx->CSSetShaderResources(0,1,emptyRead);
                    ctx->CSSetUnorderedAccessViews(0,1,emptyWrite,nullptr);
                    ID3D11Buffer* none=nullptr;
                    ctx->CSSetConstantBuffers(1,1,&none);
                }
                ID3D11ShaderResourceView* reads[16]{};
                for(UINT i=0;i<c.n;i++)reads[i]=c.read[i]<64?resources[c.read[i]].srv.Get():external[c.read[i]-64];
                if(!c.op) {
                    ID3D11UnorderedAccessView* writes[8]{};
                    for(UINT i=0;i<c.m;i++)writes[i]=c.write[i]==67?telemetry.view.Get():resources[c.write[i]].uav.Get();
                    ctx->CSSetShader(c.cs.Get(),nullptr,0);
                    ctx->CSSetShaderResources(0,c.n,reads);
                    ctx->CSSetUnorderedAccessViews(0,c.m,writes,nullptr);
                    if(c.limits)ctx->DispatchIndirect(args.Get(),0);else ctx->Dispatch(c.x,c.y,c.z);
                    ctx->CSSetUnorderedAccessViews(0,c.m,emptyWrite,nullptr);
                    ctx->CSSetShaderResources(0,c.n,emptyRead);
                } else {
                    ID3D11RenderTargetView* outputs[8]{};
                    for(UINT i=0;i<c.m;i++)outputs[i]=c.write[i]==68?target:resources[c.write[i]].rtv.Get();
                    D3D11_VIEWPORT vp{0,0,float(c.width),float(c.height),0,1};
                    ctx->RSSetViewports(1,&vp);
                    ctx->OMSetBlendState(blends[c.mode].Get(),nullptr,UINT_MAX);
                    ctx->OMSetRenderTargets(c.m,outputs,nullptr);
                    ctx->VSSetShaderResources(0,c.n,reads);ctx->PSSetShaderResources(0,c.n,reads);
                    ctx->VSSetShader(c.vs.Get(),nullptr,0);ctx->PSSetShader(c.ps.Get(),nullptr,0);
                    if(c.limits)ctx->DrawInstancedIndirect(args.Get(),0);else ctx->DrawInstanced(c.x,c.y,0,0);
                    ctx->VSSetShaderResources(0,c.n,emptyRead);ctx->PSSetShaderResources(0,c.n,emptyRead);
                    ctx->OMSetRenderTargets(0,nullptr,nullptr);
                }
            }
        }
        return true;
    }
};
