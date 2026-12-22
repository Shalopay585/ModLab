# Official NVIDIA DLSS SDK 310.9.16. Cached privately, never export SDK files to the author.
$ErrorActionPreference='Stop'
$revision='9981c6350dc58c0ce21f024fd65e31e851c31689'
$cache=Join-Path (Split-Path -Parent $PSScriptRoot) "artifacts/DLSS-$revision"
$files=@{
    'LICENSE.txt'='D4216E39EBEF5F9B50A6712EBB37BEEB5379862A67733A9999C651F21592AAF0'
    'include/nvsdk_ngx.h'='DC38E7467CF415379C9D12AE1B6E4A494C453ED92720FB53E92AECB523E7B848'
    'include/nvsdk_ngx_defs.h'='EA23F33497CD274860D1C25A97644FCE807DCB0037C594547203343103FAD03E'
    'include/nvsdk_ngx_defs_dlssd.h'='2E97FE1595B1334F71B51724F2CB67496E8C296A7A2EEC5606DA53055882E716'
    'include/nvsdk_ngx_helpers.h'='5BCBADFE7478B802CF6D3ACA4DC5DDD7D0889B99726E69C63F9E9BD555F44471'
    'include/nvsdk_ngx_helpers_cuda.h'='F2851A76107BDF4FBCB7B261F3C35573C312D8ECB4BC18FB02D9E2CEC7705042'
    'include/nvsdk_ngx_helpers_d3d.h'='EC75224F36ED6580BAAF250FA83620405AD81A1D98C2C436654A0C9CF6A6B8BA'
    'include/nvsdk_ngx_helpers_dlssd_d3d.h'='6DF9D02C6F47FEEE3AFC8D12340A9F554A7DDCE4DDACB1B6A13A42B26C2C6293'
    'include/nvsdk_ngx_loader.h'='ABDF5F66A692620538357D29FDF78E3E2A677EE8140B7A638962ECB766585E75'
    'include/nvsdk_ngx_params.h'='943BC8CC5CDAE03B6303016FBAD3183636F2335AE27A2D18776798C3B4EFABBC'
    'include/nvsdk_ngx_params_dlssd.h'='D41E3BA8F1D72583B55273092C99BF426DC4A0D46DE827229E25D5B1325A370E'
    'lib/Windows_x86_64/rel/nvngx_dlss.dll'='D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E'
    'lib/Windows_x86_64/rel/nvngx_dlssd.dll'='B49435AE346F227FEAFE7BBE937D88277EA0EE7323975EC06488F377FDB46CEE'
    'lib/Windows_x86_64/x64/nvsdk_ngx_s.lib'='7B9A5239C1145AF5F645AB472AA066F9EA79DB36AC819562312AAE69D65F3765'
}
foreach($name in $files.Keys) {
    $path=Join-Path $cache $name
    if(!(Test-Path -LiteralPath $path)) {
        $null=New-Item -ItemType Directory -Force (Split-Path -Parent $path)
        $tmp="$path.$([Guid]::NewGuid()).partial"
        Invoke-WebRequest "https://raw.githubusercontent.com/NVIDIA/DLSS/$revision/$name" -OutFile $tmp
        if((Get-FileHash -LiteralPath $tmp).Hash -ne $files[$name]){throw "Unexpected DLSS download $name"}
        [IO.File]::Move($tmp,$path)
    }
    if((Get-FileHash -LiteralPath $path).Hash -ne $files[$name]){throw "Unexpected DLSS SDK file $name"}
    if($name.EndsWith('.dll')) {
        $signature=Get-AuthenticodeSignature -LiteralPath $path
        if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike 'CN=NVIDIA Corporation,*'){
            throw "Invalid NVIDIA signature on $name"
        }
    }
}
$cache
