// In-process library for the isolated compiler. No external dxc process or user include paths.
#include <windows.h>
#include <dxcapi.h>
#include <wrl/client.h>
#include <cstring>
#include <algorithm>
using Microsoft::WRL::ComPtr;
extern "C" __declspec(dllexport) int CompileScene(const char* text,UINT size,void* output,UINT capacity,char* message,UINT length) {
    static HMODULE dx=LoadLibraryExW(L"dxcompiler.dll",nullptr,LOAD_LIBRARY_SEARCH_APPLICATION_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
    if(!dx)return -1;
    auto create=reinterpret_cast<DxcCreateInstanceProc>(GetProcAddress(dx,"DxcCreateInstance"));
    ComPtr<IDxcUtils> utils;
    ComPtr<IDxcCompiler3> compiler;
    ComPtr<IDxcIncludeHandler> includes;
    if(!create || FAILED(create(CLSID_DxcUtils,IID_PPV_ARGS(&utils))) ||
       FAILED(create(CLSID_DxcCompiler,IID_PPV_ARGS(&compiler))) ||
       FAILED(utils->CreateDefaultIncludeHandler(&includes)))return -2;
    const wchar_t* args[]={L"-T",L"cs_6_6",L"-E",L"main",L"-I",L".",L"-I",L"Sdk",L"-enable-16bit-types",L"-HV",L"2021",L"-O3",L"-Qstrip_debug",L"-Qstrip_reflect"};
    DxcBuffer source{text,size,DXC_CP_UTF8};
    ComPtr<IDxcResult> result;
    if(FAILED(compiler->Compile(&source,args,ARRAYSIZE(args),includes.Get(),IID_PPV_ARGS(&result))))return -3;
    HRESULT status=E_FAIL;
    if(FAILED(result->GetStatus(&status)) || FAILED(status)){
        ComPtr<IDxcBlobUtf8> errors;
        if(SUCCEEDED(result->GetOutput(DXC_OUT_ERRORS,IID_PPV_ARGS(&errors),nullptr)) && errors && length)
            memcpy(message,errors->GetStringPointer(),(std::min)(size_t(length-1),errors->GetStringLength()));
        return -4;
    }
    ComPtr<IDxcBlob> blob;
    if(FAILED(result->GetResult(&blob)) || !blob || blob->GetBufferSize()>capacity)return -5;
    memcpy(output,blob->GetBufferPointer(),blob->GetBufferSize());
    return int(blob->GetBufferSize());
}
