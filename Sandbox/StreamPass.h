#pragma once
#include <vector>
#include <algorithm>

// A stream is private to one signed view. The dispatch table is immutable.
// The argument buffer is accessible only to the compiler's fixed clamping kernel.
struct StreamPass {
    using UAV=Microsoft::WRL::ComPtr<ID3D11UnorderedAccessView>;
    using SRV=Microsoft::WRL::ComPtr<ID3D11ShaderResourceView>;
    struct Kernel { UINT mode; Microsoft::WRL::ComPtr<ID3D11ComputeShader> shader; };
    std::vector<Kernel> kernels;
    Microsoft::WRL::ComPtr<ID3D11VertexShader> vertex;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> pixelShader;
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> depth;
    Microsoft::WRL::ComPtr<ID3D11Buffer> args;
    Microsoft::WRL::ComPtr<ID3D11BlendState> blend;
    UAV items,indices,grid,map,sprites,arguments;
    SRV image,instances,occlusion;
    UINT capacity=0,bins=0,slots=0,cells=0,start=0,end=0;

    bool create(ID3D11Device* d,const BYTE* data,UINT length,const int* dims,UINT width,UINT height) {
        auto next=[&](){UINT value=0;if(length>=4){memcpy(&value,data,4);data+=4;length-=4;}return value;};
        if(next()!=0x31525453u)return false;
        capacity=next();bins=next();slots=next();
        if(!capacity||capacity>2097152||!bins||bins>262144||slots>1048576)return false;
        UINT64 volume=1;
        for(UINT i=0;i<3;i++){if(dims[i]<1||dims[i]>2048)return false;volume*=dims[i];}
        if(volume>8388480)return false;
        cells=UINT(volume);
        bool repeating=false,finished=false;
        while(length) {
            UINT mode=next();
            if(length<32||memcmp(data,"DXBC",4))return false;
            UINT bytes;memcpy(&bytes,data+24,4);
            if(bytes<32||bytes>length||mode==0||mode>14||kernels.size()>36)return false;
            if(mode==13){
                if(!slots||vertex||FAILED(d->CreateVertexShader(data,bytes,nullptr,&vertex)))return false;
            } else if(mode==14){
                if(!slots||pixelShader||FAILED(d->CreatePixelShader(data,bytes,nullptr,&pixelShader)))return false;
            } else {
                if(mode==8){if(repeating||end)return false;start=UINT(kernels.size());repeating=true;}
                if(mode==9){if(!repeating)return false;end=UINT(kernels.size());repeating=false;}
                if(mode>=10)finished=true;
                if((finished&&mode<10)||(mode==12&&!slots))return false;
                Kernel k{mode,{}};
                if(FAILED(d->CreateComputeShader(data,bytes,nullptr,&k.shader)))return false;
                kernels.emplace_back(std::move(k));
            }
            length-=bytes;data+=bytes;
        }
        if(repeating||kernels.empty()||(slots && (!vertex||!pixelShader||kernels.back().mode!=12)))return false;
        auto buffer=[&](UAV& dst,UINT count,bool structured,SRV* read=nullptr,bool indirect=false){
            D3D11_BUFFER_DESC b{};
            b.ByteWidth=count*(structured?16:4);
            b.BindFlags=D3D11_BIND_UNORDERED_ACCESS|(read?D3D11_BIND_SHADER_RESOURCE:0);
            b.MiscFlags=structured?D3D11_RESOURCE_MISC_BUFFER_STRUCTURED:indirect?D3D11_RESOURCE_MISC_DRAWINDIRECT_ARGS:0;
            b.StructureByteStride=structured?16:0;
            Microsoft::WRL::ComPtr<ID3D11Buffer> storage;
            if(FAILED(d->CreateBuffer(&b,nullptr,&storage)))return false;
            if(indirect)args=storage;
            D3D11_UNORDERED_ACCESS_VIEW_DESC u{};
            u.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;u.Buffer.NumElements=count;
            u.Format=structured?DXGI_FORMAT_UNKNOWN:(dst.GetAddressOf()==grid.GetAddressOf()?DXGI_FORMAT_R32_SINT:DXGI_FORMAT_R32_UINT);
            return SUCCEEDED(d->CreateUnorderedAccessView(storage.Get(),&u,dst.GetAddressOf())) &&
                (!read||SUCCEEDED(d->CreateShaderResourceView(storage.Get(),nullptr,read->GetAddressOf())));
        };
        if(!buffer(items,capacity*8,true)||!buffer(indices,2*bins+513+3*capacity,false)||!buffer(grid,2*cells,false))return false;
        D3D11_TEXTURE3D_DESC t{};
        t.Width=dims[0];t.Height=dims[1];t.Depth=dims[2];t.MipLevels=1;t.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
        t.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
        Microsoft::WRL::ComPtr<ID3D11Texture3D> tex;
        if(FAILED(d->CreateTexture3D(&t,nullptr,&tex))||FAILED(d->CreateUnorderedAccessView(tex.Get(),nullptr,&map))||
            FAILED(d->CreateShaderResourceView(tex.Get(),nullptr,&image)))return false;
        if(!slots)return true;
        if(!buffer(sprites,slots*2,true,&instances)||!buffer(arguments,4,false,nullptr,true))return false;
        D3D11_TEXTURE2D_DESC z{};
        z.Width=width;z.Height=height;z.MipLevels=z.ArraySize=z.SampleDesc.Count=1;z.Format=DXGI_FORMAT_R32_FLOAT;
        z.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> values;
        if(FAILED(d->CreateTexture2D(&z,nullptr,&values))||FAILED(d->CreateRenderTargetView(values.Get(),nullptr,&depth))||
            FAILED(d->CreateShaderResourceView(values.Get(),nullptr,&occlusion)))return false;
        D3D11_BLEND_DESC desc{};
        auto& b=desc.RenderTarget[0];
        b.BlendEnable=TRUE;b.BlendOp=b.BlendOpAlpha=D3D11_BLEND_OP_ADD;
        b.SrcBlend=D3D11_BLEND_SRC_ALPHA;b.SrcBlendAlpha=D3D11_BLEND_ONE;
        b.DestBlend=b.DestBlendAlpha=D3D11_BLEND_INV_SRC_ALPHA;
        b.RenderTargetWriteMask=D3D11_COLOR_WRITE_ENABLE_ALL;
        return SUCCEEDED(d->CreateBlendState(&desc,&blend));
    }
    UINT repeats(const float* v) const {
        return end && v[105]>=1?UINT((std::min)(8.f,v[105])):1;
    }
    bool fits(const float* v,UINT budget) const {
        UINT num=0;
        for(const auto& k:kernels)num+=k.mode>=10?1:UINT(v[41]);
        if(end)num+=(end-start+1)*(repeats(v)-1)*UINT(v[41]);
        return num<=budget;
    }
    void run(ID3D11DeviceContext* ctx,ID3D11Buffer* params,ID3D11UnorderedAccessView* counters,const float* v,bool first) {
        UINT size=v[104]>=1?UINT((std::min)(float(capacity),v[104])):capacity;
        UINT steps=UINT(v[41]);
        const UINT zero[4]{};
        if(first)ctx->ClearUnorderedAccessViewUint(items.Get(),zero);
        ctx->ClearUnorderedAccessViewUint(grid.Get(),zero);
        ctx->CSSetConstantBuffers(0,1,&params);
        ID3D11UnorderedAccessView* targets[]={items.Get(),indices.Get(),grid.Get(),map.Get(),sprites.Get(),nullptr,nullptr,counters};
        for(UINT s=0;s<steps;s++){
            ctx->ClearUnorderedAccessViewUint(indices.Get(),zero);
            UINT iteration=0;
            for(UINT i=0;i<kernels.size();++i){
                auto& k=kernels[i];UINT m=k.mode;
                if(m>=10&&s+1<steps)break;
                UINT threads=m==2?bins:(m==3||m==11)?cells:m==4?1:size;
                UINT groups=m==5?(bins+511)/512:m==6||m==12?1:(threads+127)/128;
                D3D11_MAPPED_SUBRESOURCE mapped{};
                if(FAILED(ctx->Map(params,0,D3D11_MAP_WRITE_DISCARD,0,&mapped)))return;
                memcpy(mapped.pData,v,108*sizeof(float));
                auto u=static_cast<float*>(mapped.pData);
                u[7]=v[43];u[11]=float(i);u[15]=first&&s==0?1.f:0.f;
                u[39]=float(iteration);u[40]=float(s);
                ctx->Unmap(params,0);
                targets[5]=m==12?arguments.Get():nullptr;
                ctx->CSSetUnorderedAccessViews(0,8,targets,nullptr);
                ctx->CSSetShader(k.shader.Get(),nullptr,0);
                ctx->Dispatch(groups,1,1);
                if(m==9 && ++iteration<repeats(v))i=start-1;
            }
        }
        ID3D11UnorderedAccessView* empty[8]{};
        ctx->CSSetUnorderedAccessViews(0,8,empty,nullptr);
    }
    void draw(ID3D11DeviceContext* ctx,ID3D11RenderTargetView* color,ID3D11ShaderResourceView* rays,ID3D11Buffer* params,ID3D11SamplerState* sampler) {
        if(!slots)return;
        ctx->OMSetRenderTargets(1,&color,nullptr);
        ctx->OMSetBlendState(blend.Get(),nullptr,0xffffffff);
        ctx->VSSetShader(vertex.Get(),nullptr,0);
        ctx->VSSetConstantBuffers(0,1,&params);
        ctx->VSSetSamplers(0,1,&sampler);
        ID3D11ShaderResourceView* inputs[]={instances.Get(),rays};
        ctx->VSSetShaderResources(0,2,inputs);
        ctx->PSSetShaderResources(10,1,occlusion.GetAddressOf());
        ctx->PSSetShader(pixelShader.Get(),nullptr,0);
        ctx->DrawInstancedIndirect(args.Get(),0);
    }
};
