Shader "Hidden/ModLab/View"
{
 SubShader
 {
  Tags { "RenderPipeline"="UniversalPipeline" }
  ZTest Always ZWrite Off Cull Off
  HLSLINCLUDE
  #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
  #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
  TEXTURE2D_X_FLOAT(_ModDepth);
  float4 CopyColor(Varyings i):SV_Target {
      return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture,sampler_LinearClamp,i.texcoord,0);
  }
  float4 WorldRay(Varyings i):SV_Target {
      float2 uv=i.texcoord;
      float raw=SAMPLE_TEXTURE2D_X_LOD(_ModDepth,sampler_PointClamp,uv,0).r;
      float3 eye=GetCameraPositionWS();
      float3 ray=normalize(ComputeWorldSpacePosition(uv,0.5,UNITY_MATRIX_I_VP)-eye);
      float distanceWS=raw<=0.0000001 ? 65000.0 : min(64000.0,length(ComputeWorldSpacePosition(uv,raw,UNITY_MATRIX_I_VP)-eye));
      return float4(ray,distanceWS);
  }
  ENDHLSL
  Pass {
   HLSLPROGRAM
   #pragma vertex Vert
   #pragma fragment CopyColor
   ENDHLSL
  }
  Pass {
   HLSLPROGRAM
   #pragma vertex Vert
   #pragma fragment WorldRay
   ENDHLSL
  }
  Pass {
   Blend SrcAlpha OneMinusSrcAlpha
   ColorMask RGB
   HLSLPROGRAM
   #pragma vertex Vert
   #pragma fragment CopyColor
   ENDHLSL
  }
 }
}
