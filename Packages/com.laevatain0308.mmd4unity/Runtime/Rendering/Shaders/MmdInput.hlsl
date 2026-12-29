#ifndef MMD_INPUT_INCLUDED
#define MMD_INPUT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"

// Unified UnityPerMaterial CBUFFER shared across all built-in MMD shaders and passes
// (ForwardLit/Unlit, Outline, ShadowCaster, DepthOnly, DepthNormals, MotionVectors)
// to guarantee 100% SRP Batcher compatibility with zero per-pass layout drift.
CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    float4 _BaseColor;
    float4 _AmbientColor;
    float4 _SpecularColor;
    float _SpecularPower;
    float _SphereMode;
    float _UseToon;
    float4 _EdgeColor;
    float _EdgeWidth;
    float _EdgeEnable;
    float _EdgeWidthScale;
    float _EdgeZOffset;
    float _Cutoff;
    float _Surface;
    float _Cull;
    float _ReceiveShadows;
    float _CastShadows;
    float _LightIntensityScale;
    float _SceneAmbientInfluence;
    float _AddPrecomputedVelocity;
    float4 _TextureMul;
    float4 _TextureAdd;
    float4 _SphereMul;
    float4 _SphereAdd;
    float4 _ToonMul;
    float4 _ToonAdd;

    // Stylized Toon parameters
    float4 _ShadowColor;
    float _ShadowColorStrength;
    float _ShadowStep;
    float _ShadowFeather;
    float4 _RimColor;
    float _RimIntensity;
    float _RimPower;
    float _RimFeather;
    float _RimLightMask;
    float _LightMaxLimit;

    // PBR Lit parameters
    float _Metallic;
    float _Smoothness;
    float _BumpScale;
    float _OcclusionStrength;
    float4 _EmissionColor;
    float _SphereIntensity;
    float _SpecularHighlights;
    float _EnvironmentReflections;
CBUFFER_END

TEXTURE2D(_SphereMap);
SAMPLER(sampler_SphereMap);
TEXTURE2D(_ToonMap);
SAMPLER(sampler_MmdLinearClamp);
TEXTURE2D(_MetallicGlossMap);
SAMPLER(sampler_MetallicGlossMap);
TEXTURE2D(_OcclusionMap);
SAMPLER(sampler_OcclusionMap);

#endif
