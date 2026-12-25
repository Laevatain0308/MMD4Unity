Shader "MMD/Lit"
{
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)

        _MetallicGlossMap("Metallic Map", 2D) = "white" {}
        _Metallic("Metallic", Range(0, 1)) = 0.0
        _Smoothness("Smoothness", Range(0, 1)) = 0.35

        [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1.0

        _OcclusionMap("Occlusion Map", 2D) = "white" {}
        _OcclusionStrength("Occlusion Strength", Range(0, 1)) = 1.0

        [HDR] _EmissionColor("Emission Color", Color) = (0, 0, 0, 1)

        _SphereMap("Sphere Map", 2D) = "black" {}
        [Enum(Off,0,Multiply,1,Add,2,SubTexture,3)] _SphereMode("Sphere Mode", Float) = 0
        _SphereIntensity("Sphere Intensity", Range(0, 2)) = 1.0

        [ToggleUI] _EdgeEnable("Enable Outline", Float) = 1
        _EdgeColor("Outline Color", Color) = (0, 0, 0, 1)
        _EdgeWidth("Outline Width", Float) = 1.0
        _EdgeWidthScale("Outline Scale", Range(0, 3)) = 1.0
        _EdgeZOffset("Outline Z-Offset", Range(0, 2)) = 0.0

        [ToggleUI] _SpecularHighlights("Specular Highlights", Float) = 1
        [ToggleUI] _EnvironmentReflections("Environment Reflections", Float) = 1
        [ToggleUI] _ReceiveShadows("Receive Shadows", Float) = 1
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
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }

        // -------------------------------------------------------------------
        // Forward Pass (URP 17.6 PBR + Forward / Forward+ + PMX Compatibility)
        // -------------------------------------------------------------------
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]
            ZWrite [_ZWrite]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0

            #pragma vertex MmdLitVertex
            #pragma fragment MmdLitFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local_fragment _OCCLUSIONMAP
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma shader_feature_local_fragment _ENVIRONMENTREFLECTIONS_OFF

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "MmdCommon.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                float4 uv1        : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float2 uv1         : TEXCOORD1;
                float3 positionWS  : TEXCOORD2;
                float3 normalWS    : TEXCOORD3;
                half3  vertexSH    : TEXCOORD4;
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                half4  fogAndVertLight : TEXCOORD5;
            #else
                half   fogFactor   : TEXCOORD5;
            #endif
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR) && !defined(_RECEIVE_SHADOWS_OFF)
                float4 shadowCoord : TEXCOORD6;
            #endif
            #if defined(_NORMALMAP)
                float4 tangentWS   : TEXCOORD7;
            #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings MmdLitVertex(Attributes input)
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
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.positionCS = posInputs.positionCS;
                output.positionWS = posInputs.positionWS;
                output.normalWS = normalWS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.uv1 = input.uv1.xy;
                output.vertexSH = SampleSHVertex(normalWS);

                half fogFactor = ComputeFogFactor(posInputs.positionCS.z);
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                half3 vertexLight = VertexLighting(posInputs.positionWS, normalWS);
                output.fogAndVertLight = half4(fogFactor, vertexLight);
            #else
                output.fogFactor = fogFactor;
            #endif

            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR) && !defined(_RECEIVE_SHADOWS_OFF)
                output.shadowCoord = GetShadowCoord(posInputs);
            #endif

            #if defined(_NORMALMAP)
                float3 tanWS = dot(input.tangentOS.xyz, input.tangentOS.xyz) > 0.001
                    ? TransformObjectToWorldDir(input.tangentOS.xyz)
                    : float3(0, 0, 0);
                output.tangentWS = float4(tanWS, input.tangentOS.w * GetOddNegativeScale());
            #endif
                return output;
            }

            half4 MmdLitFragment(Varyings input, half facing : VFACE) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float4 texSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                float alpha = saturate(_BaseColor.a * texSample.a);
                MmdClipCutout(alpha);

                float3 normalWS = SafeNormalize(input.normalWS);
                if (facing < 0)
                    normalWS = -normalWS;

            #if defined(_NORMALMAP)
                float3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv), _BumpScale);
                normalWS = MmdApplyNormalMap(normalWS, input.positionWS, input.uv, input.tangentWS, normalTS);
            #endif

                float3 texLin = ApplyMmdMulAddLinear(texSample.rgb, _TextureMul, _TextureAdd, 1.0);
                float3 albedoLin = _BaseColor.rgb * texLin;
                float3 emissionLin = _EmissionColor.rgb;
                ApplyMmdSpherePBR(albedoLin, emissionLin, normalWS, input.uv1, _SphereIntensity);

            #if defined(_METALLICSPECGLOSSMAP)
                half4 specGloss = SAMPLE_TEXTURE2D(_MetallicGlossMap, sampler_MetallicGlossMap, input.uv);
                half metallic = specGloss.r;
                half smoothness = specGloss.a * _Smoothness;
            #else
                half metallic = _Metallic;
                half smoothness = _Smoothness;
            #endif

            #if defined(_OCCLUSIONMAP)
                half occSample = SAMPLE_TEXTURE2D(_OcclusionMap, sampler_OcclusionMap, input.uv).g;
                half occlusion = LerpWhiteTo(occSample, _OcclusionStrength);
            #else
                half occlusion = 1.0h;
            #endif

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = albedoLin;
                surfaceData.metallic = metallic;
                surfaceData.specular = half3(0.0h, 0.0h, 0.0h);
                surfaceData.smoothness = smoothness;
                surfaceData.normalTS = half3(0.0h, 0.0h, 1.0h);
                surfaceData.emission = emissionLin;
                surfaceData.occlusion = occlusion;
                surfaceData.alpha = alpha;

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
            #if defined(_RECEIVE_SHADOWS_OFF)
                inputData.shadowCoord = float4(0, 0, 0, 0);
            #elif defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                inputData.shadowCoord = input.shadowCoord;
            #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
            #else
                inputData.shadowCoord = float4(0, 0, 0, 0);
            #endif
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogAndVertLight.x);
                inputData.vertexLighting = input.fogAndVertLight.yzw;
            #else
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
            #endif
                inputData.bakedGI = SampleSHPixel(input.vertexSH, normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                half4 color = UniversalFragmentPBR(inputData, surfaceData);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                color.a = alpha;
                return color;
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
