# Stage only the pinned NVIDIA shader inputs. No upstream build scripts run.
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
$rev='303b408ab81790a5051abd7573830b7a4112eb8e'
$donut='e50042f4bbd762971cc90431261e967404855b81'
$cache=Join-Path (Split-Path $PSScriptRoot) "artifacts/RTXPT-$rev"
$files=[ordered]@{
    'LICENSE.txt'='4ACF7F549C77D403BCDCB713C76CB6BE784BB2A0247FC7468AFB249A3BEE65FE'
    'Rtxpt/Shaders/IntroSample/IntroPathTracer.hlsl'='7E4B969F3ADBBD891E7251A5FD1E596A0E8BA97647B2B837E21395752314F291'
    'Rtxpt/Shaders/IntroSample/IntroSampleCommon.hlsli'='70FD7B2876F4256697A2A6925A2322B1FE6F3536ABE870AC4BAF197B925BB65F'
    'Rtxpt/Shaders/PathTracer/Utils/NoiseAndSequences.hlsli'='7AF52E148B7FEC73A03A2E8402DFF2BA91D8D82CB2B7181CAF61A6562E484F55'
    'Rtxpt/Shaders/PathTracer/Utils/Math/MathHelpers.hlsli'='C03419824033DF3542D38E7259BD4D0939E3CBDDDF58BA93C18D34783EDE901C'
    'Rtxpt/Shaders/PathTracer/Utils/Geometry.hlsli'='CF2BD899AF94BA720F1C4AF9FA1AF8C9396DB93A40296B7F443BEBF5047537CE'
    'External/Donut/LICENSE.txt'='25179DAE1293243F83E3C1293BD8C13DBBAC4DD544F51A40A2DBB7C7CFD6E18A'
    'External/Donut/include/donut/shaders/brdf.hlsli'='597371484C784B0FA2A29A0D57DB0D8FEE80D8A5E6506E268766C7005E956D37'
}
$source=@{}
foreach($file in $files.Keys) {
    $path=Join-Path $cache $file
    if(!(Test-Path -LiteralPath $path)) {
        New-Item -ItemType Directory -Force -Path (Split-Path $path)|Out-Null
        $url=if($file.StartsWith('External/Donut/')){"Donut/$donut/"+$file.Substring('External/Donut/'.Length)}else{"RTXPT/$rev/$file"}
        Invoke-WebRequest "https://raw.githubusercontent.com/NVIDIA-RTX/$url" -OutFile $path -MaximumRetryCount 2
    }
    $body=[IO.File]::ReadAllText($path).Replace([string][char]13+[char]10,[string][char]10)
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($body)))
    if($hash -ne $files[$file]) {throw "Unexpected NVIDIA source for $file"}
    if($file.EndsWith('LICENSE.txt')) {
        $license=if($file.StartsWith('External/')){'Donut'}else{'RTXPT'}
        [IO.File]::WriteAllText("$Output/NVIDIA-$license-LICENSE.txt",$body)
    } else {
        $source[[IO.Path]::GetFileNameWithoutExtension($file)]=$body.Split([char]10)
    }
}

# One-based excerpts are specific to the verified v1.9.0 sources. Adapt only
# scene, launch and binding boundaries around NVIDIA's IntroSample integrator.
function Select-RTXPTSource([string]$name,[int]$first,[int]$last) {
    if(!$source.ContainsKey($name) -or $last -gt $source[$name].Length){throw "Invalid range for $name"}
    ($source[$name][($first-1)..($last-1)] -join [char]10)
}
$library=@(
    Select-RTXPTSource IntroPathTracer 1 10
    Select-RTXPTSource NoiseAndSequences 58 86
    Select-RTXPTSource Geometry 17 30
    Select-RTXPTSource MathHelpers 265 271
    Select-RTXPTSource brdf 59 62
    Select-RTXPTSource brdf 205 230
    Select-RTXPTSource IntroSampleCommon 89 114
    Select-RTXPTSource IntroSampleCommon 283 351
    Select-RTXPTSource IntroSampleCommon 389 405
    Select-RTXPTSource IntroPathTracer 42 89
    Select-RTXPTSource IntroPathTracer 100 112
    '    float3 lightDir = -sun.xyz; float sinHalfAngle = .00465;'
    '    float3 radiance = energy.rgb; float solidAngle = 1; uint numInfinite = 1;'
    Select-RTXPTSource IntroPathTracer 161 176
    '    return result;'
    '}'
    'float3 IntegrateRTXPT(uint2 pixelPos) {'
    Select-RTXPTSource IntroPathTracer 240 240
    '    float3 motionVector = 0; float NumBounces = bounces-1;'
    Select-RTXPTSource IntroPathTracer 246 255
    '    payload = TraceSurface(rayDesc);'
    Select-RTXPTSource IntroPathTracer 258 387
    '    float3 envRadiance = Environment(pathContext.rayDirection);'
    Select-RTXPTSource IntroPathTracer 389 395
    '    return pathRadiance;'
    '}'
) -join [char]10
# Emissive triangles in the snapshot are encountered by continuation rays.
# There is no separate Donut emitter table, so those hits always contribute.
$library=$library.Replace('g_Const.ptConsts.frameIndex','sampleIndex').Replace('g_Const.ptConsts.fireflyFilterThreshold','16.0')
$library=$library.Replace('pathContext.prevBounceNeeCovered = true;', 'pathContext.prevBounceNeeCovered = false;')
[IO.File]::WriteAllText("$Output/RTXPT_Intro.hlsli",$library)
