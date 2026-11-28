// Far tree impostors (TreeImpostors.cs, WorldBuilder far scenery): quads baked into the far scenery meshes, one per
// tree. All four corners sit at the tree's foot; TEXCOORD0 holds the corner's offset (metres, scaled), TEXCOORD1
// the tree's layer in the texture arrays and its turn about the vertical (radians). The vertex shader turns the quad
// towards the camera and picks the two nearest of _Frames views like FreeVeloImpostor.shader; layers not baked yet
// (_Ready) are collapsed.
Shader "FreeVelo/ImpostorFar"
{
    Properties
    {
        _Albedo ("Albedo frames", 2DArray) = "" {}
        _Normals ("Object-space normal frames", 2DArray) = "" {}
        _Frames ("Frames", Float) = 8
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE
        #pragma require 2darray
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D_ARRAY(_Albedo);
        SAMPLER(sampler_Albedo);
        TEXTURE2D_ARRAY(_Normals);
        SAMPLER(sampler_Normals);

        CBUFFER_START(UnityPerMaterial)
            float _Frames;
            float _Cutoff;
            float4 _Ready[8];
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION; // the tree's foot
            float2 corner : TEXCOORD0;    // x across, y up (metres, scaled)
            float2 data : TEXCOORD1;      // layer, turn (radians)
            float2 uv : TEXCOORD2;        // within one frame
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float4 uv : TEXCOORD0;
            float2 layerBlend : TEXCOORD1;
            float2 turn : TEXCOORD2; // sin, cos
            float fog : TEXCOORD3;
        };

        Varyings FarVertex(Attributes input)
        {
            Varyings o = (Varyings)0;
            int layer = (int)(input.data.x + 0.5);
            float ready = _Ready[layer >> 2][layer & 3];
            float3 foot = TransformObjectToWorld(input.positionOS.xyz);
            float3 toCamera = GetCameraPositionWS() - foot;
            float2 flat = toCamera.xz / max(length(toCamera.xz), 1e-4);
            float3 right = float3(-flat.y, 0, flat.x);
            float3 positionWS = foot + (right * input.corner.x) + float3(0, input.corner.y, 0);
            o.positionCS = ready > 0.5 ? TransformWorldToHClip(positionWS) : float4(0, 0, 0, 1);

            float turn = input.data.y;
            float f = frac(((atan2(toCamera.x, toCamera.z) - turn) / (2 * PI)) + 2) * _Frames;
            float f0 = floor(f);
            float f1 = fmod(f0 + 1, _Frames);
            o.layerBlend = float2(layer, f - f0);
            o.uv = float4((f0 + input.uv.x) / _Frames, input.uv.y, (f1 + input.uv.x) / _Frames, input.uv.y);
            o.turn = float2(sin(turn), cos(turn));
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        half4 FarAlbedo(Varyings i)
        {
            half4 a = SAMPLE_TEXTURE2D_ARRAY(_Albedo, sampler_Albedo, i.uv.xy, i.layerBlend.x);
            half4 b = SAMPLE_TEXTURE2D_ARRAY(_Albedo, sampler_Albedo, i.uv.zw, i.layerBlend.x);
            half4 c = lerp(a, b, i.layerBlend.y);
            clip(c.a - _Cutoff);
            return c;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex FarVertex
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 Frag(Varyings i) : SV_Target
            {
                half4 albedo = FarAlbedo(i);
                half3 a = SAMPLE_TEXTURE2D_ARRAY(_Normals, sampler_Normals, i.uv.xy, i.layerBlend.x).rgb;
                half3 b = SAMPLE_TEXTURE2D_ARRAY(_Normals, sampler_Normals, i.uv.zw, i.layerBlend.x).rgb;
                float3 n = normalize((lerp(a, b, i.layerBlend.y) * 2) - 1);
                // The tree's turn about the vertical (Unity's Euler y): object space to world.
                float3 normalWS = float3((n.x * i.turn.y) + (n.z * i.turn.x), n.y, (-n.x * i.turn.x) + (n.z * i.turn.y));
                Light light = GetMainLight();
                half3 color = albedo.rgb * ((light.color * saturate(dot(normalWS, light.direction))) + SampleSH(normalWS));
                return half4(MixFog(color, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Off
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex FarVertex
            #pragma fragment Frag

            half4 Frag(Varyings i) : SV_Target
            {
                FarAlbedo(i);
                return 0;
            }
            ENDHLSL
        }
    }
}
