Shader "MMD/Unlit"
{
    Properties
    {
        [MainTexture] _BaseMap("Main Texture", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)

        _SphereMap("Sphere Map", 2D) = "black" {}
        [Enum(Off,0,Multiply,1,Add,2,SubTexture,3)] _SphereMode("Sphere Mode", Float) = 0

        [ToggleUI] _EdgeEnable("Enable Outline", Float) = 1
        _EdgeColor("Outline Color", Color) = (0, 0, 0, 1)
        _EdgeWidth("Outline Width", Float) = 1.0
        _EdgeWidthScale("Outline Scale", Range(0, 3)) = 1.0
        _EdgeZOffset("Outline Z-Offset", Range(0, 2)) = 0.0

        [ToggleUI] _CastShadows("Cast Shadows", Float) = 1

        [Enum(Opaque,0,Cutout,1,Transparent,2)] _Surface("Surface Mode", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
        _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
        [HideInInspector] _SrcBlend("__src", Float) = 1
        [HideInInspector] _DstBlend("__dst", Float) = 0
        [HideInInspector] _SrcBlendAlpha("__srcA", Float) = 1
        [HideInInspector] _DstBlendAlpha("__dstA", Float) = 0
        [ToggleUI] _ZWrite("ZWrite", Float) = 1
        [HideInInspector] _AddPrecomputedVelocity("_AddPrecomputedVelocity", Float) = 1

        // PMX Material Morph runtime factors (driven by MaterialPropertyBlock)
        [HideInInspector] _TextureMul("Texture Mul", Vector) = (1, 1, 1, 1)
        [HideInInspector] _TextureAdd("Texture Add", Vector) = (0, 0, 0, 0)
        [HideInInspector] _SphereMul("Sphere Mul", Vector) = (1, 1, 1, 1)
        [HideInInspector] _SphereAdd("Sphere Add", Vector) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Unlit"
            "IgnoreProjector" = "True"
        }

        // -------------------------------------------------------------------
        // Forward Pass (Lightweight Unlit + PMX Sphere / Morphs / Fog)
        // -------------------------------------------------------------------
        Pass
        {
            Name "ForwardUnlit"
            Tags { "LightMode" = "UniversalForward" }

            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]
            ZWrite [_ZWrite]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0

            #pragma vertex MmdUnlitVertex
            #pragma fragment MmdUnlitFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "MmdCommon.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float4 uv1        : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float2 uv1        : TEXCOORD1;
                float3 normalWS   : TEXCOORD2;
                float  fogFactor  : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings MmdUnlitVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                if (_BaseColor.a <= 0.001)
                {
                    output.positionCS = float4(0, 0, 0, 0);
                    return output;
                }

                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = posInputs.positionCS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.uv1 = input.uv1.xy;
                output.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                return output;
            }

            half4 MmdUnlitFragment(Varyings input, half facing : VFACE) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float4 texSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                float alpha = saturate(_BaseColor.a * texSample.a);
                MmdClipCutout(alpha);

                float3 normalWS = SafeNormalize(input.normalWS);
                if (facing < 0)
                    normalWS = -normalWS;

                float3 texLin = ApplyMmdMulAddLinear(texSample.rgb, _TextureMul, _TextureAdd, 1.0);
                float3 colorLin = _BaseColor.rgb * texLin;
                colorLin = ApplyMmdSphereLinear(colorLin, normalWS, input.uv1);
                colorLin = MixFog(colorLin, input.fogFactor);
                return half4(colorLin, alpha);
            }
            ENDHLSL
        }

        // -------------------------------------------------------------------
        // Outline Pass (drawn by opt-in MmdOutlineRendererFeature)
        // -------------------------------------------------------------------
        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "MmdOutline" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite [_ZWrite]
            Cull Front

            HLSLPROGRAM
            #pragma target 3.0

            #pragma vertex MmdOutlineVertex
            #pragma fragment MmdOutlineFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "MmdCommon.hlsl"
            ENDHLSL
        }

        // -------------------------------------------------------------------
        // ShadowCaster Pass
        // -------------------------------------------------------------------
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0

            #pragma vertex MmdShadowVertex
            #pragma fragment MmdShadowFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_instancing

            #include "MmdCommon.hlsl"
            ENDHLSL
        }

        // -------------------------------------------------------------------
        // DepthOnly Pass
        // -------------------------------------------------------------------
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0

            #pragma vertex MmdDepthVertex
            #pragma fragment MmdDepthFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_instancing

            #include "MmdCommon.hlsl"
            ENDHLSL
        }

        // -------------------------------------------------------------------
        // DepthNormals Pass
        // -------------------------------------------------------------------
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0

            #pragma vertex MmdDepthNormalsVertex
            #pragma fragment MmdDepthNormalsFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_instancing

            #include "MmdCommon.hlsl"
            ENDHLSL
        }

        // -------------------------------------------------------------------
        // MotionVectors Pass (consumes TEXCOORD5 precomputed velocity)
        // -------------------------------------------------------------------
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }

            ColorMask RG

            HLSLPROGRAM
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma shader_feature_local_vertex _ADD_PRECOMPUTED_VELOCITY

            #include "MmdInput.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
    CustomEditor "MMD.Editor.Inspectors.MmdShaderGUI"
}
