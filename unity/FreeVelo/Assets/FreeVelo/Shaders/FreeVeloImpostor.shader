// Tree impostors (TreeImpostors.cs): an upright quad that turns about its own vertical axis towards the camera and
// shows the tree as it was rendered from that side. The atlas holds _Frames views round the tree (frame k seen from
// azimuth k * 360° / _Frames in the tree's own space, 0 = from +Z); the two nearest views are blended. Albedo and
// object-space normals are baked, so the sun and the sky light the picture like the 3D tree (no shadows: impostors
// only stand beyond the shadow distance).
Shader "FreeVelo/Impostor"
{
    Properties
    {
        _BaseMap ("Albedo frames", 2D) = "white" {}
        _NormalMap ("Object-space normal frames", 2D) = "gray" {}
        _Frames ("Frames", Float) = 8
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);
        TEXTURE2D(_NormalMap);
        SAMPLER(sampler_NormalMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            float _Frames;
            float _Cutoff;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION; // x across the picture, y up (metres, unscaled)
            float2 uv : TEXCOORD0;        // within one frame
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float4 uv : TEXCOORD0;   // xy: nearer frame, zw: the next one
            float blend : TEXCOORD1;
            float fog : TEXCOORD2;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        Varyings ImpostorVertex(Attributes input)
        {
            Varyings o = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, o);

            float3 center = TransformObjectToWorld(float3(0, 0, 0));
            float scaleX = length(float3(UNITY_MATRIX_M._m00, UNITY_MATRIX_M._m10, UNITY_MATRIX_M._m20));
            float scaleY = length(float3(UNITY_MATRIX_M._m01, UNITY_MATRIX_M._m11, UNITY_MATRIX_M._m21));
            float3 toCamera = GetCameraPositionWS() - center;
            float2 flat = toCamera.xz / max(length(toCamera.xz), 1e-4);
            // The picture's right as the bake camera saw it: cross(up, forward) with forward = -toCamera.
            float3 right = float3(-flat.y, 0, flat.x);
            float3 positionWS = center + (right * (input.positionOS.x * scaleX)) + float3(0, input.positionOS.y * scaleY, 0);
            o.positionCS = TransformWorldToHClip(positionWS);

            // The camera's direction in the tree's own space picks the frames.
            float3 d = mul((float3x3)UNITY_MATRIX_I_M, toCamera);
            float f = frac((atan2(d.x, d.z) / (2 * PI)) + 1) * _Frames;
            float f0 = floor(f);
            float f1 = fmod(f0 + 1, _Frames);
            o.blend = f - f0;
            o.uv = float4((f0 + input.uv.x) / _Frames, input.uv.y, (f1 + input.uv.x) / _Frames, input.uv.y);
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        half4 ImpostorAlbedo(Varyings i)
        {
            half4 c = lerp(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv.xy), SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv.zw), i.blend);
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
            #pragma vertex ImpostorVertex
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                half4 albedo = ImpostorAlbedo(i);
                half3 n = lerp(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, i.uv.xy).rgb, SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, i.uv.zw).rgb, i.blend);
                float3 normalWS = normalize(TransformObjectToWorldNormal(normalize((n * 2) - 1)));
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
            #pragma vertex ImpostorVertex
            #pragma fragment Frag
            #pragma multi_compile_instancing

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                ImpostorAlbedo(i);
                return 0;
            }
            ENDHLSL
        }
    }
}
