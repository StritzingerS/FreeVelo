// Contact shade on the ground (WorldBuilder: under houses and trees): a flat quad lying on the ground whose texture's
// alpha darkens what is already drawn there (multiplied), so walls and trunks stand in their own soft shade instead
// of sitting hard on the grass. Fades with the fog. Instanced.
Shader "FreeVelo/GroundShade"
{
    Properties
    {
        _BaseMap ("Shade (alpha)", 2D) = "white" {}
        _Strength ("Darkest", Range(0, 1)) = 0.45
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-50" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend DstColor Zero
            ZWrite Off
            ZTest LEqual
            Offset -2, -2
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Strength;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float fog : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a;
                half shade = 1 - (_Strength * a);
                // With fog the shade fades out with what it darkens (without fog it stays as it is).
                #if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
                shade = lerp(1, shade, saturate(ComputeFogIntensity(i.fog)));
                #endif
                return half4(shade, shade, shade, 1);
            }
            ENDHLSL
        }
    }
}
