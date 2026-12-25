Shader "MMD/Stylized Toon"
{
    Properties
    {
        [MainTexture] _BaseMap("Main Texture", 2D) = "white" {}
        [MainColor] _BaseColor("Diffuse Color", Color) = (1, 1, 1, 1)
        _AmbientColor("Ambient Color", Color) = (0.5, 0.5, 0.5, 1)
        _SpecularColor("Specular Color", Color) = (0, 0, 0, 1)
        _SpecularPower("Specular Power", Float) = 5.0

        _SphereMap("Sphere Map", 2D) = "black" {}
        [Enum(Off,0,Multiply,1,Add,2,SubTexture,3)] _SphereMode("Sphere Mode", Float) = 0

        _ToonMap("Toon Map", 2D) = "white" {}
        [ToggleUI] _UseToon("Use Toon", Float) = 1
        _ShadowColor("Shadow Tint", Color) = (0.78, 0.76, 0.86, 1)
        _ShadowColorStrength("Shadow Tint Strength", Range(0, 1)) = 0.35
        _ShadowStep("Shadow Threshold", Range(-1, 1)) = 0.0
        _ShadowFeather("Shadow Feather", Range(0.001, 1)) = 0.08

        _RimColor("Rim Color", Color) = (1, 1, 1, 1)
        _RimIntensity("Rim Intensity", Range(0, 2)) = 0.35
        _RimPower("Rim Power", Range(0.5, 10)) = 3.5
        _RimFeather("Rim Feather", Range(0.01, 1)) = 0.25
        _RimLightMask("Rim Light Direction Mask", Range(0, 1)) = 0.6

        [ToggleUI] _EdgeEnable("Enable Outline", Float) = 1
        _EdgeColor("Outline Color", Color) = (0, 0, 0, 1)
        _EdgeWidth("Outline Width", Float) = 1.0
        _EdgeWidthScale("Outline Scale", Range(0, 3)) = 1.0
        _EdgeZOffset("Outline Z-Offset", Range(0, 2)) = 0.0

        _LightIntensityScale("Light Scale", Range(0, 2)) = 0.85
        _SceneAmbientInfluence("Scene Ambient Blend", Range(0, 1)) = 0.35
        _LightMaxLimit("Light Max Limit", Range(0.5, 4)) = 1.2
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
        [HideInInspector] _ToonMul("Toon Mul", Vector) = (1, 1, 1, 1)
        [HideInInspector] _ToonAdd("Toon Add", Vector) = (0, 0, 0, 0)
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
        // Forward Pass (Modern Anime Cel / Rim Toon + Full URP Forward / Forward+)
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

            #pragma vertex MmdToonVertex
            #pragma fragment MmdToonFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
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
                float  fogFactor   : TEXCOORD5;
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR) && !defined(_RECEIVE_SHADOWS_OFF)
                float4 shadowCoord : TEXCOORD6;
            #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings MmdToonVertex(Attributes input)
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
                output.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR) && !defined(_RECEIVE_SHADOWS_OFF)
                output.shadowCoord = GetShadowCoord(posInputs);
            #endif
                return output;
            }

            float3 ClampLightIrradiance(float3 irradiance)
            {
                float maxChannel = max(irradiance.r, max(irradiance.g, irradiance.b));
                if (maxChannel > _LightMaxLimit)
                    irradiance *= (_LightMaxLimit / maxChannel);
                return irradiance;
            }

            void AccumulateStylizedAdditionalLight(Light light, float3 normalWS, float3 viewDirWS, float3 albedoLin, float feather, inout float3 colorLin)
            {
            #if defined(_RECEIVE_SHADOWS_OFF)
                float atten = light.distanceAttenuation;
            #else
                float atten = light.distanceAttenuation * light.shadowAttenuation;
            #endif
                float ndl = dot(normalWS, light.direction);
                float celStep = smoothstep(_ShadowStep - feather, _ShadowStep + feather, ndl);
                float3 lightCol = ClampLightIrradiance(light.color * (atten * _LightIntensityScale));
                colorLin += albedoLin * lightCol * celStep;
                if (_SpecularPower > 0.001)
                {
                    float3 addHalf = SafeNormalize(light.direction + viewDirWS);
                    float addSpec = pow(saturate(dot(normalWS, addHalf)), max(_SpecularPower, 1.0));
                    colorLin += _SpecularColor.rgb * lightCol * (celStep * addSpec);
                }
            }

            half4 MmdToonFragment(Varyings input, half facing : VFACE) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float4 texSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                float alpha = saturate(_BaseColor.a * texSample.a);
                MmdClipCutout(alpha);

                float3 normalWS = SafeNormalize(input.normalWS);
                if (facing < 0)
                    normalWS = -normalWS;
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);

                uint meshRenderingLayers = GetMeshRenderingLayer();
            #if defined(_RECEIVE_SHADOWS_OFF)
                Light mainLight = GetMainLight();
                float mainShadow = 1.0;
            #else
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    float4 shadowCoord = input.shadowCoord;
                #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                #else
                    float4 shadowCoord = float4(0, 0, 0, 0);
                #endif
                half4 shadowMask = half4(1, 1, 1, 1);
                Light mainLight = GetMainLight(shadowCoord, input.positionWS, shadowMask);
                float mainShadow = mainLight.shadowAttenuation;
            #endif

                float3 texLin = ApplyMmdMulAddLinear(texSample.rgb, _TextureMul, _TextureAdd, 1.0);
                float3 albedoLin = _BaseColor.rgb * texLin;
                albedoLin = ApplyMmdSphereLinear(albedoLin, normalWS, input.uv1);

            #ifdef _LIGHT_LAYERS
                bool mainLightMatched = IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers);
            #else
                bool mainLightMatched = true;
            #endif

                float ndl = mainLightMatched ? dot(normalWS, mainLight.direction) : -1.0;
                float feather = max(_ShadowFeather, 0.001);
                float celRamp = smoothstep(_ShadowStep - feather, _ShadowStep + feather, ndl);
                float shadowAtten = min(celRamp, mainShadow);

                // Combine PMX Toon LUT (preserving _ToonMul/_ToonAdd morphs) with stylized shadow tint
                float3 toonLUT = SampleMmdToonLinear(shadowAtten);
                float3 shadowTint = lerp(1.0, _ShadowColor.rgb, _ShadowColorStrength);
                float3 shadowMul = toonLUT * lerp(shadowTint, 1.0, shadowAtten);

                float3 mainLightCol = mainLightMatched ? mainLight.color * mainLight.distanceAttenuation : 0.0;
                float3 shAmbient = SampleSHPixel(input.vertexSH, normalWS);
                float3 ambientLin = lerp(_AmbientColor.rgb, shAmbient, _SceneAmbientInfluence);
                float3 baseIrradiance = ClampLightIrradiance(mainLightCol * _LightIntensityScale + ambientLin);

                float3 colorLin = albedoLin * baseIrradiance * shadowMul;

                // Main light stylized specular
                if (mainLightMatched && _SpecularPower > 0.001)
                {
                    float3 halfVec = SafeNormalize(mainLight.direction + viewDirWS);
                    float spec = pow(saturate(dot(normalWS, halfVec)), max(_SpecularPower, 1.0));
                    colorLin += _SpecularColor.rgb * mainLightCol * (mainShadow * _LightIntensityScale * spec);
                }

                // View-dependent Fresnel Rim Light (direction-masked to lit side)
                if (_RimIntensity > 0.001)
                {
                    float ndv = saturate(dot(normalWS, viewDirWS));
                    float fresnel = pow(1.0 - ndv, max(_RimPower, 0.1));
                    float rimFeather = max(_RimFeather, 0.001);
                    float rimMask = smoothstep(0.5 - rimFeather * 0.5, 0.5 + rimFeather * 0.5, fresnel);
                    float dirMask = lerp(1.0, saturate(ndl * 0.5 + 0.5) * mainShadow, _RimLightMask);
                    float3 rimTint = lerp(1.0, ClampLightIrradiance(max(mainLightCol, 0.25)), 0.5);
                    colorLin += _RimColor.rgb * rimTint * (rimMask * dirMask * _RimIntensity);
                }

                // URP Additional Lights (Forward & Forward+ / Clustered)
            #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                uint pixelLightCount = GetAdditionalLightsCount();

                #if USE_CLUSTER_LIGHT_LOOP
                [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
                {
                    CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                #if defined(_RECEIVE_SHADOWS_OFF)
                    Light light = GetAdditionalLight(lightIndex, inputData.positionWS);
                #else
                    Light light = GetAdditionalLight(lightIndex, inputData.positionWS, shadowMask);
                #endif
                #ifdef _LIGHT_LAYERS
                    if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                #endif
                    {
                        AccumulateStylizedAdditionalLight(light, normalWS, viewDirWS, albedoLin, feather, colorLin);
                    }
                }
                #endif

                LIGHT_LOOP_BEGIN(pixelLightCount)
                #if defined(_RECEIVE_SHADOWS_OFF)
                    Light light = GetAdditionalLight(lightIndex, inputData.positionWS);
                #else
                    Light light = GetAdditionalLight(lightIndex, inputData.positionWS, shadowMask);
                #endif
                #ifdef _LIGHT_LAYERS
                    if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                #endif
                    {
                        AccumulateStylizedAdditionalLight(light, normalWS, viewDirWS, albedoLin, feather, colorLin);
                    }
                LIGHT_LOOP_END
            #endif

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
