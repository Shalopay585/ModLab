// Native feature probe, no Unity session or generated assets.
#include <cstdio>
#define MODLAB_PATH_CHECK
#include <memory>
#include "../Sandbox/HardwarePath.h"
#ifdef MODLAB_DX12
#include <d3d11on12.h>
#endif
int main(){
    setvbuf(stdout,nullptr,_IONBF,0);
    ComPtr<ID3D11Device> device; ComPtr<ID3D11DeviceContext> ctx;
#ifdef MODLAB_DX12
    ComPtr<ID3D12Device> native;
    ComPtr<ID3D12CommandQueue> queue;
    D3D12_COMMAND_QUEUE_DESC direct{};
    if(FAILED(D3D12CreateDevice(nullptr,D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(&native))) ||
       FAILED(native->CreateCommandQueue(&direct,IID_PPV_ARGS(&queue))))return 10;
    IUnknown* queues[]={queue.Get()};
    if(FAILED(D3D11On12CreateDevice(native.Get(),0,nullptr,0,queues,1,0,&device,&ctx,nullptr)))return 11;
#else
    if(FAILED(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&device,nullptr,&ctx)))return 1;
#endif
    const float face[]={-3,-3,2,6,3,3,2,1,-3,-3,2,0,6,0,0,0,3,6,0,0,.9f,.05f,.01f,1};
    HardwarePath pass;
    ID3D12CommandQueue* submission=nullptr;
#ifdef MODLAB_DX12
    submission=queue.Get();
#endif
    try {pass.init(device.Get(),32,32,face,6,2,submission);}
    catch(HRESULT hr){printf("DXR 1.1 unavailable: %08lx\n",hr);return 2;}
    const float state[]={0,0,0,0,0,0,0,0,0,0,-1,0,4,4,4,0,0,0,0,0,0,0,0,0,-1,1,1,0,2,0,0,0,0,-2,0,0};
    ComPtr<ID3D11Resource> src;pass.image->GetResource(&src);
    D3D11_TEXTURE2D_DESC d{};
    d.Width=d.Height=32;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
    d.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> dst;
    if(FAILED(device->CreateTexture2D(&d,nullptr,&dst)))return 3;
    for(int i=0;i<7;i++){
        pass.render(ctx.Get(),state);ctx->CopyResource(dst.Get(),src.Get());pass.releaseRead(ctx.Get());
    }
    D3D11_MAPPED_SUBRESOURCE m{};
    if(!pass.image||FAILED(ctx->Map(dst.Get(),0,D3D11_MAP_READ,0,&m)))return 4;
    auto px=reinterpret_cast<unsigned short*>(static_cast<BYTE*>(m.pData)+16*m.RowPitch)+16*4;
    bool red=px[0]>px[1] && px[1]>px[2] && px[3]==0x3c00;
    printf("DXR center pixel (half) %x %x %x %x\n",px[0],px[1],px[2],px[3]);
    ctx->Unmap(dst.Get(),0);
    if(!red || pass.rtxptState==1)return 5;
#ifdef MODLAB_RTXPT
    float selected[36]{};
    memcpy(selected,state,sizeof selected);
    selected[27]=.32f;selected[31]=.15f;selected[35]=1;
    for(int i=0;i<8;i++){
        pass.render(ctx.Get(),selected);ctx->CopyResource(dst.Get(),src.Get());pass.releaseRead(ctx.Get());
        if(pass.rtxptState!=1 || pass.frame.frame!=UINT(i+1))return 6;
    }
    if(FAILED(ctx->Map(dst.Get(),0,D3D11_MAP_READ,0,&m)))return 7;
    px=reinterpret_cast<unsigned short*>(static_cast<BYTE*>(m.pData)+16*m.RowPitch)+16*4;
    printf("RTXPT center pixel (half) %x %x %x %x\n",px[0],px[1],px[2],px[3]);
    red=px[0]>px[1] && px[1]>px[2] && px[0]<0x7c00 && px[3]==0x3c00;
    ctx->Unmap(dst.Get(),0);
    if(!red)return 8;
    pass.render(ctx.Get(),state);ctx->CopyResource(dst.Get(),src.Get());pass.releaseRead(ctx.Get());
    if(pass.frame.frame!=1 || pass.rtxptState!=0)return 9;
    if(FAILED(ctx->Map(dst.Get(),0,D3D11_MAP_READ,0,&m)))return 12;
    ctx->Unmap(dst.Get(),0);
    // Verify teardown if nothing reads the last dispatched frame.
    pass.render(ctx.Get(),state);pass.releaseRead(ctx.Get());
    for(int i=0;i<500 && pass.fence->GetCompletedValue()<pass.serial;i++)Sleep(10);
    if(pass.fence->GetCompletedValue()<pass.serial)ExitProcess(13);
    printf("PASS RTXPT switch, readback and return to DXR\n");
#endif
    return 0;
}
