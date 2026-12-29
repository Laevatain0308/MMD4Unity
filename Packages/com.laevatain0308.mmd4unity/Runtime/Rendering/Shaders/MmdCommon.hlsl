#ifndef MMD_COMMON_INCLUDED
#define MMD_COMMON_INCLUDED

#include "MmdInput.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

float3 MmdToGamma(float3 c)
{
#if defined(UNITY_COLORSPACE_GAMMA)
    return max(c, 0.0);
#else
    return LinearToSRGB(max(c, 0.0));
#endif
}

float3 MmdToLinear(float3 c)
{
#if defined(UNITY_COLORSPACE_GAMMA)
    return max(c, 0.0);
#else
    return SRGBToLinear(max(c, 0.0));
#endif
}

// PMX 2.0 material texture/sphere/toon morph factor formula in sRGB space.
// neutral = 1 for multiply/base/toon, 0 for additive sphere.
float3 ApplyMmdMulAddSRGB(float3 cSRGB, float4 mulFactor, float4 addFactor, float3 neutral)
{
    cSRGB = lerp(neutral, cSRGB * mulFactor.rgb, saturate(mulFactor.a));
    cSRGB = saturate(cSRGB + (cSRGB - 1.0) * addFactor.a) + addFactor.rgb;
    return cSRGB;
}

// Fast-path Linear helper: zero pow() when no material morph is active (coherent uniform branch).
float3 ApplyMmdMulAddLinear(float3 cLin, float4 mulFactor, float4 addFactor, float3 neutral)
{
    if (all(mulFactor == float4(1.0, 1.0, 1.0, 1.0)) && all(addFactor == float4(0.0, 0.0, 0.0, 0.0)))
        return cLin;
    return MmdToLinear(ApplyMmdMulAddSRGB(MmdToGamma(cLin), mulFactor, addFactor, neutral));
}

// Only clip in fragment when Cutout (_ALPHATEST_ON) is active.
// Opaque and non-cutout Transparent skip fragment discard to preserve GPU Early-Z / HSR.
// Whole-material hiding (_BaseColor.a <= 0.001) is handled in vertex shader & renderer Draw().
void MmdClipCutout(float alpha)
{
#if defined(_ALPHATEST_ON)
    clip(alpha - _Cutoff);
#endif
}

float3 ApplyMmdSphereLinear(float3 colorLin, float3 normalWS, float2 extraUV1)
{
    int mode = (int)round(_SphereMode);
    if (mode <= 0)
        return colorLin;

    float2 spUV;
    if (mode == 3)
    {
        spUV = extraUV1;
    }
    else
    {
        float3 normalVS = SafeNormalize(mul((float3x3)UNITY_MATRIX_V, normalWS));
        spUV = normalVS.xy * 0.5 + 0.5;
    }

    float3 spLin = SAMPLE_TEXTURE2D(_SphereMap, sampler_SphereMap, spUV).rgb;
    if (mode == 2)
    {
        spLin = ApplyMmdMulAddLinear(spLin, _SphereMul, _SphereAdd, 0.0);
        return colorLin + spLin;
    }
    else
    {
        spLin = ApplyMmdMulAddLinear(spLin, _SphereMul, _SphereAdd, 1.0);
        return colorLin * spLin;
    }
}

// PBR-friendly Sphere map helper: Multiply/SubTexture modulate albedo; Add contributes to emission.
void ApplyMmdSpherePBR(inout float3 albedoLin, inout float3 emissionLin, float3 normalWS, float2 extraUV1, float sphereIntensity)
{
    int mode = (int)round(_SphereMode);
    if (mode <= 0 || sphereIntensity <= 1e-4)
        return;

    float2 spUV;
    if (mode == 3)
    {
        spUV = extraUV1;
    }
    else
    {
        float3 normalVS = SafeNormalize(mul((float3x3)UNITY_MATRIX_V, normalWS));
        spUV = normalVS.xy * 0.5 + 0.5;
    }

    float3 spLin = SAMPLE_TEXTURE2D(_SphereMap, sampler_SphereMap, spUV).rgb;
    if (mode == 2)
    {
        spLin = ApplyMmdMulAddLinear(spLin, _SphereMul, _SphereAdd, 0.0);
        emissionLin += spLin * sphereIntensity;
    }
    else
    {
        spLin = ApplyMmdMulAddLinear(spLin, _SphereMul, _SphereAdd, 1.0);
        albedoLin *= lerp(1.0, spLin, saturate(sphereIntensity));
    }
}

// Applies tangent-space normal map, falling back to screen-space cotangent frame for PMX meshes without vertex tangents.
float3 MmdApplyNormalMap(float3 normalWS, float3 positionWS, float2 uv, float4 tangentWS, float3 normalTS)
{
    float3 n = SafeNormalize(normalWS);
    float3 t;
    float3 b;
    if (dot(tangentWS.xyz, tangentWS.xyz) > 0.001)
    {
        t = SafeNormalize(tangentWS.xyz);
        b = tangentWS.w * cross(n, t);
    }
    else
    {
        float3 dp1 = ddx(positionWS);
        float3 dp2 = ddy(positionWS);
        float2 duv1 = ddx(uv);
        float2 duv2 = ddy(uv);
        float3 dp2perp = cross(dp2, n);
        float3 dp1perp = cross(n, dp1);
        t = dp2perp * duv1.x + dp1perp * duv2.x;
        b = dp2perp * duv1.y + dp1perp * duv2.y;
        float invMax = rsqrt(max(dot(t, t), dot(b, b)) + 1e-10);
        t *= invMax;
        b *= invMax;
    }
    return SafeNormalize(t * normalTS.x + b * normalTS.y + n * normalTS.z);
}

float3 SampleMmdToonLinear(float litFactor)
{
    if (_UseToon <= 0.5)
        return 1.0;
    float v = clamp(litFactor, 0.02, 0.98);
    float3 toonLin = SAMPLE_TEXTURE2D(_ToonMap, sampler_MmdLinearClamp, float2(0.5, v)).rgb;
    return ApplyMmdMulAddLinear(toonLin, _ToonMul, _ToonAdd, 1.0);
}

// Computes classic MMD base diffuse + ambient in sRGB (per-vertex) and converts once to Linear.
float3 ComputeMmdBaseLitLinear(float3 normalWS)
{
    float3 diffSRGB = MmdToGamma(_BaseColor.rgb);
    float3 ambSRGB = MmdToGamma(_AmbientColor.rgb);
    float3 mainLightSRGB = MmdToGamma(_MainLightColor.rgb) * _LightIntensityScale;
    float3 shSRGB = MmdToGamma(SampleSHVertex(normalWS));
    float3 effectiveAmb = ambSRGB * lerp(1.0, shSRGB, _SceneAmbientInfluence);
    return MmdToLinear(saturate(diffSRGB * mainLightSRGB + effectiveAmb));
}

// ---------------------------------------------------------------------------
// Outline Pass (Forward SRPDefaultUnlit, inverted hull with vertex edgeScale)
// ---------------------------------------------------------------------------
struct MmdOutlineAttributes
{
    float4 positionOS      : POSITION;
    float3 normalOS        : NORMAL;
    float2 uv              : TEXCOORD0;
    float  edgeScaleOffset : TEXCOORD6;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct MmdOutlineVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv         : TEXCOORD0;
    float  fogFactor  : TEXCOORD1;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

MmdOutlineVaryings MmdOutlineVertex(MmdOutlineAttributes input)
{
    MmdOutlineVaryings output = (MmdOutlineVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    // Only collapse triangles on material-uniform disabled conditions so partial-edgeScale
    // triangles (e.g. around lips/eyelids) never collapse a single vertex to clip origin.
    float baseWidth = _EdgeEnable * _EdgeWidth * _EdgeWidthScale;
    if (baseWidth <= 1e-5 || _EdgeColor.a <= 1e-4 || _BaseColor.a <= 1e-4)
    {
        output.positionCS = float4(0, 0, 0, 0);
        return output;
    }

    float edgeScale = max(0.0, 1.0 + input.edgeScaleOffset);
    float width = baseWidth * edgeScale;

    VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
    float3 normalVS = mul((float3x3)UNITY_MATRIX_V, normalWS);
    float2 clipNormal = mul((float2x2)UNITY_MATRIX_P, normalVS.xy);
    float len = length(clipNormal);
    clipNormal = len > 1e-6 ? (clipNormal / len) : float2(0.0, 0.0);

    float4 posCS = posInputs.positionCS;
    if (width > 1e-5)
    {
        float2 pixelSizeNDC = (_ScreenParams.zw - 1.0) * 2.0;
        // Maintain crisp >= ~0.85px line at close range and attenuate gently with distance
        // (works for both 16-unit native MMD scale and 1.6m meter-scaled models).
        float distAtten = rcp(1.0 + max(posCS.w, 0.0) * 0.02);
        float pixelWidth = max(width * 5.4 * distAtten, min(0.85, width * 9.0));
        posCS.xy += clipNormal * pixelSizeNDC * pixelWidth * posCS.w;
    }

    // View-space Z push-back (Z-Offset / Z-Fade): pushes outline depth away from camera
    // without distorting screen-space XY alignment, preventing dirty inner outlines on
    // concave facial features (mouth, nostrils, eyelids). Scaled by object world scale so
    // the same material value works on both native PMX scale and meter-scaled models.
    if (_EdgeZOffset > 1e-5)
    {
        float objScale = length(float3(UNITY_MATRIX_M[0].x, UNITY_MATRIX_M[1].x, UNITY_MATRIX_M[2].x));
        float3 pushedVS = posInputs.positionVS;
        pushedVS.z -= _EdgeZOffset * objScale;
        float4 pushedCS = TransformWViewToHClip(pushedVS);
        float pushedNDCZ = pushedCS.z / max(abs(pushedCS.w), 1e-5);
        float minZ = min(UNITY_NEAR_CLIP_VALUE, UNITY_RAW_FAR_CLIP_VALUE);
        float maxZ = max(UNITY_NEAR_CLIP_VALUE, UNITY_RAW_FAR_CLIP_VALUE);
        posCS.z = clamp(pushedNDCZ, minZ, maxZ) * posCS.w;
    }

    output.positionCS = posCS;
    output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
    output.fogFactor = ComputeFogFactor(posCS.z);
    return output;
}

half4 MmdOutlineFragment(MmdOutlineVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    float texAlpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a;
    float alpha = saturate(_BaseColor.a * texAlpha);
    // Avoid speckling outlines on semi-transparent overlay shells (e.g., hair AO layers)
    clip(alpha - 0.5);

    float3 col = MixFog(_EdgeColor.rgb, input.fogFactor);
    return half4(col, saturate(_EdgeColor.a * alpha));
}

// ---------------------------------------------------------------------------
// ShadowCaster Pass
// ---------------------------------------------------------------------------
float3 _LightDirection;
float3 _LightPosition;

struct MmdShadowAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float2 uv         : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct MmdShadowVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv         : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

MmdShadowVaryings MmdShadowVertex(MmdShadowAttributes input)
{
    MmdShadowVaryings output = (MmdShadowVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    if (_CastShadows <= 0.5 || _BaseColor.a <= 0.001)
    {
        output.positionCS = float4(0, 0, 0, 0);
        return output;
    }

    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
#if _CASTING_PUNCTUAL_LIGHT_SHADOW
    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
#else
    float3 lightDirectionWS = _LightDirection;
#endif
    float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
#if UNITY_REVERSED_Z
    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
#else
    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
#endif
    output.positionCS = positionCS;
    output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
    return output;
}

half4 MmdShadowFragment(MmdShadowVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(_ALPHATEST_ON)
    float alpha = saturate(_BaseColor.a * SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a);
    clip(alpha - _Cutoff);
#endif
    return 0;
}

// ---------------------------------------------------------------------------
// DepthOnly Pass (Early-Z friendly: no fragment clip unless _ALPHATEST_ON)
// ---------------------------------------------------------------------------
struct MmdDepthAttributes
{
    float4 positionOS : POSITION;
#if defined(_ALPHATEST_ON)
    float2 uv         : TEXCOORD0;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct MmdDepthVaryings
{
    float4 positionCS : SV_POSITION;
#if defined(_ALPHATEST_ON)
    float2 uv         : TEXCOORD0;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

MmdDepthVaryings MmdDepthVertex(MmdDepthAttributes input)
{
    MmdDepthVaryings output = (MmdDepthVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    if (_BaseColor.a <= 0.001)
    {
        output.positionCS = float4(0, 0, 0, 0);
        return output;
    }
    output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
#if defined(_ALPHATEST_ON)
    output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
#endif
    return output;
}

half MmdDepthFragment(MmdDepthVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(_ALPHATEST_ON)
    float alpha = saturate(_BaseColor.a * SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a);
    clip(alpha - _Cutoff);
#endif
    return input.positionCS.z;
}

// ---------------------------------------------------------------------------
// DepthNormals Pass (Early-Z friendly: no fragment clip unless _ALPHATEST_ON)
// ---------------------------------------------------------------------------
struct MmdDepthNormalsAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
#if defined(_ALPHATEST_ON)
    float2 uv         : TEXCOORD0;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct MmdDepthNormalsVaryings
{
    float4 positionCS : SV_POSITION;
    float3 normalWS   : TEXCOORD0;
#if defined(_ALPHATEST_ON)
    float2 uv         : TEXCOORD1;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

MmdDepthNormalsVaryings MmdDepthNormalsVertex(MmdDepthNormalsAttributes input)
{
    MmdDepthNormalsVaryings output = (MmdDepthNormalsVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    if (_BaseColor.a <= 0.001)
    {
        output.positionCS = float4(0, 0, 0, 0);
        return output;
    }
    output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
#if defined(_ALPHATEST_ON)
    output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
#endif
    return output;
}

half4 MmdDepthNormalsFragment(MmdDepthNormalsVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(_ALPHATEST_ON)
    float alpha = saturate(_BaseColor.a * SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a);
    clip(alpha - _Cutoff);
#endif
    float3 n = NormalizeNormalPerPixel(input.normalWS);
#if defined(_GBUFFER_NORMALS_OCT)
    float2 octNormalWS = PackNormalOctQuadEncode(n);
    float2 remappedOctNormalWS = saturate(octNormalWS * 0.5 + 0.5);
    half3 packedNormalWS = PackFloat2To888(remappedOctNormalWS);
    return half4(packedNormalWS, 0.0);
#else
    return half4(n, 0.0);
#endif
}

#endif
