// Bakes a tree's impostor frames (TreeImpostors.cs): pass 0 writes the unlit albedo (texture × colour, alpha 1 where
// the tree is), pass 1 its object-space normal (0.5 * n + 0.5). Drawn by a command buffer with an orthographic
// view per frame; never used for normal rendering.
Shader "Hidden/FreeVelo/ImpostorBake"
{
    Properties
    {
        _BaseMap ("Base", 2D) = "white" {}
        _BaseColor ("Colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha cutoff (-1: none)", Float) = -1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            float _Cutoff;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 normalOS : TEXCOORD0;
            float2 uv : TEXCOORD1;
        };

        Varyings Vert(Attributes input)
        {
            Varyings o;
            o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            o.normalOS = input.normalOS;
            o.uv = TRANSFORM_TEX(input.uv, _BaseMap);
            return o;
        }

        half4 Albedo(Varyings i)
        {
            half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv) * _BaseColor;
            clip(c.a - _Cutoff);
            return c;
        }
        ENDHLSL

        Pass
        {
            Name "Albedo"
            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings i) : SV_Target
            {
                return half4(Albedo(i).rgb, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Normal"
            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings i) : SV_Target
            {
                Albedo(i);
                return half4((normalize(i.normalOS) * 0.5) + 0.5, 1);
            }
            ENDHLSL
        }
    }
}
