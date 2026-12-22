#pragma once
#include <d3d11.h>
#include <wrl/client.h>
#include <mutex>
#include <cstring>

// Render-thread producer. Copy only this pass's integer reductions, asynchronously.
// No D3D context is touched by the public scripting thread.
class FieldTelemetry {
    friend struct Pass; // Copies the private DXR scene counters into the same readback ring.
    using Query = Microsoft::WRL::ComPtr<ID3D11Query>;
    using Buffer = Microsoft::WRL::ComPtr<ID3D11Buffer>;
    struct Sample {
        Query disjoint, begin, middle, end, done;
        Buffer staging;
    };
    static constexpr UINT depth=6;
    Sample ring[depth];
    UINT head=0, pending=0;
    bool timing=true;
    ID3D11DeviceContext* recording=nullptr;
    Buffer counters;
    std::mutex mutex;
    bool ready=false;
    int snapshot[64]{};
    float elapsed[2]{};
    void retire(ID3D11DeviceContext* ctx) {
        while(pending>0) {
            auto& s=ring[head];
            constexpr UINT flags=D3D11_ASYNC_GETDATA_DONOTFLUSH;
            if(ctx->GetData(s.done.Get(),nullptr,0,flags)==S_FALSE) return;
            float compute=0,draw=0;
            D3D11_QUERY_DATA_TIMESTAMP_DISJOINT d{};
            UINT64 a=0,b=0,c=0;
            if(timing && ctx->GetData(s.disjoint.Get(),&d,sizeof d,flags)==S_OK && !d.Disjoint && d.Frequency &&
               ctx->GetData(s.begin.Get(),&a,sizeof a,flags)==S_OK &&
               ctx->GetData(s.middle.Get(),&b,sizeof b,flags)==S_OK &&
               ctx->GetData(s.end.Get(),&c,sizeof c,flags)==S_OK && c>=b && b>=a) {
                compute=float(double(b-a)*1000/double(d.Frequency));
                draw=float(double(c-b)*1000/double(d.Frequency));
            }
            D3D11_MAPPED_SUBRESOURCE mapped{};
            HRESULT hr=ctx->Map(s.staging.Get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&mapped);
            if(hr==DXGI_ERROR_WAS_STILL_DRAWING) return;
            if(SUCCEEDED(hr)) {
                std::lock_guard<std::mutex> lock(mutex);
                memcpy(snapshot,mapped.pData,sizeof snapshot);
                ctx->Unmap(s.staging.Get(),0);
                elapsed[0]=compute;
                elapsed[1]=draw;
                ready=true;
            }
            head=(head+1)%depth;
            --pending;
        }
    }
public:
    Microsoft::WRL::ComPtr<ID3D11UnorderedAccessView> view;
    bool init(ID3D11Device* device) {
        D3D11_BUFFER_DESC b{};
        b.ByteWidth=sizeof snapshot;
        b.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
        D3D11_UNORDERED_ACCESS_VIEW_DESC u{};
        u.Format=DXGI_FORMAT_R32_SINT;
        u.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;
        u.Buffer.NumElements=64;
        if(FAILED(device->CreateBuffer(&b,nullptr,&counters)) ||
           FAILED(device->CreateUnorderedAccessView(counters.Get(),&u,&view)))return false;
        b.Usage=D3D11_USAGE_STAGING;
        b.BindFlags=0;
        b.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        auto query=[&](D3D11_QUERY type,Query& dst) {
            D3D11_QUERY_DESC desc{type,0};
            return SUCCEEDED(device->CreateQuery(&desc,&dst));
        };
        for(auto& s:ring) {
            if(FAILED(device->CreateBuffer(&b,nullptr,&s.staging)) || !query(D3D11_QUERY_EVENT,s.done)) return false;
            timing=timing && query(D3D11_QUERY_TIMESTAMP_DISJOINT,s.disjoint) &&
                query(D3D11_QUERY_TIMESTAMP,s.begin) && query(D3D11_QUERY_TIMESTAMP,s.middle) && query(D3D11_QUERY_TIMESTAMP,s.end);
        }
        return true;
    }
    void begin(ID3D11DeviceContext* live,ID3D11DeviceContext* record) {
        retire(live);
        recording=record;
        if(pending<depth && timing) {
            auto& s=ring[(head+pending)%depth];
            record->Begin(s.disjoint.Get());
            record->End(s.begin.Get());
        }
        const UINT zero[4]{};
        record->ClearUnorderedAccessViewUint(view.Get(),zero);
    }
    void middle(ID3D11DeviceContext* record) {
        if(pending<depth && timing) record->End(ring[(head+pending)%depth].middle.Get());
    }
    void finish(ID3D11DeviceContext* record) {
        // D3D11 forbids ending an immediate-context disjoint query on a deferred
        // list. DXR counters are ready before the compositor list is submitted.
        if(recording)record=recording;
        recording=nullptr;
        if(pending>=depth) return;
        auto& s=ring[(head+pending)%depth];
        if(timing) {
            record->End(s.end.Get());
            record->End(s.disjoint.Get());
        }
        record->CopyResource(s.staging.Get(),counters.Get());
        record->End(s.done.Get());
        ++pending;
    }
    bool read(int* data,float* times) {
        std::lock_guard<std::mutex> lock(mutex);
        if(!ready) return false;
        memcpy(data,snapshot,sizeof snapshot);
        memcpy(times,elapsed,sizeof elapsed);
        ready=false;
        return true;
    }
};
