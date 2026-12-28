using UnityEngine;
using UnityEngine.Rendering;

namespace MMD.Runtime.Rendering
{
    public enum MmdShaderPreset
    {
        Classic = 0,
        StylizedToon = 1,
        Lit = 2,
        Unlit = 3
    }

    public enum MmdSurfaceMode
    {
        Opaque = 0,
        Cutout = 1,
        Transparent = 2
    }

    public enum MmdSphereMode
    {
        Off = 0,
        Multiply = 1,
        Add = 2,
        SubTexture = 3
    }

    /// <summary>
    /// Centralized shader property names, cached IDs, keyword/pass constants,
    /// and material state synchronization utilities shared across MMD runtime and editor code.
    /// </summary>
    public static class MmdShaderProperties
    {
        // Texture properties
        public const string BaseMapName = "_BaseMap";
        public const string SphereMapName = "_SphereMap";
        public const string ToonMapName = "_ToonMap";
        public const string MetallicGlossMapName = "_MetallicGlossMap";
        public const string BumpMapName = "_BumpMap";
        public const string OcclusionMapName = "_OcclusionMap";

        // Material colors & parameters
        public const string BaseColorName = "_BaseColor";
        public const string AmbientColorName = "_AmbientColor";
        public const string SpecularColorName = "_SpecularColor";
        public const string SpecularPowerName = "_SpecularPower";
        public const string SphereModeName = "_SphereMode";
        public const string SphereIntensityName = "_SphereIntensity";
        public const string UseToonName = "_UseToon";

        // Stylized Toon parameters
        public const string ShadowColorName = "_ShadowColor";
        public const string ShadowColorStrengthName = "_ShadowColorStrength";
        public const string ShadowStepName = "_ShadowStep";
        public const string ShadowFeatherName = "_ShadowFeather";
        public const string RimColorName = "_RimColor";
        public const string RimIntensityName = "_RimIntensity";
        public const string RimPowerName = "_RimPower";
        public const string RimFeatherName = "_RimFeather";
        public const string RimLightMaskName = "_RimLightMask";
        public const string LightMaxLimitName = "_LightMaxLimit";

        // PBR Lit parameters
        public const string MetallicName = "_Metallic";
        public const string SmoothnessName = "_Smoothness";
        public const string BumpScaleName = "_BumpScale";
        public const string OcclusionStrengthName = "_OcclusionStrength";
        public const string EmissionColorName = "_EmissionColor";
        public const string SpecularHighlightsName = "_SpecularHighlights";
        public const string EnvironmentReflectionsName = "_EnvironmentReflections";

        // Outline parameters
        public const string EdgeEnableName = "_EdgeEnable";
        public const string EdgeColorName = "_EdgeColor";
        public const string EdgeWidthName = "_EdgeWidth";
        public const string EdgeWidthScaleName = "_EdgeWidthScale";
        public const string EdgeZOffsetName = "_EdgeZOffset";

        // Lighting & rendering state
        public const string LightIntensityScaleName = "_LightIntensityScale";
        public const string SceneAmbientInfluenceName = "_SceneAmbientInfluence";
        public const string ReceiveShadowsName = "_ReceiveShadows";
        public const string CastShadowsName = "_CastShadows";
        public const string SurfaceName = "_Surface";
        public const string CullName = "_Cull";
        public const string CutoffName = "_Cutoff";
        public const string SrcBlendName = "_SrcBlend";
        public const string DstBlendName = "_DstBlend";
        public const string SrcBlendAlphaName = "_SrcBlendAlpha";
        public const string DstBlendAlphaName = "_DstBlendAlpha";
        public const string ZWriteName = "_ZWrite";
        public const string AddPrecomputedVelocityName = "_AddPrecomputedVelocity";

        // Runtime PMX material morph factors (MaterialPropertyBlock)
        public const string TextureMulName = "_TextureMul";
        public const string TextureAddName = "_TextureAdd";
        public const string SphereMulName = "_SphereMul";
        public const string SphereAddName = "_SphereAdd";
        public const string ToonMulName = "_ToonMul";
        public const string ToonAddName = "_ToonAdd";

        // Keywords & Pass names
        public const string KeywordAlphaTest = "_ALPHATEST_ON";
        public const string KeywordReceiveShadowsOff = "_RECEIVE_SHADOWS_OFF";
        public const string KeywordAddPrecomputedVelocity = "_ADD_PRECOMPUTED_VELOCITY";
        public const string KeywordNormalMap = "_NORMALMAP";
        public const string KeywordMetallicSpecGlossMap = "_METALLICSPECGLOSSMAP";
        public const string KeywordOcclusionMap = "_OCCLUSIONMAP";
        public const string KeywordSpecularHighlightsOff = "_SPECULARHIGHLIGHTS_OFF";
        public const string KeywordEnvironmentReflectionsOff = "_ENVIRONMENTREFLECTIONS_OFF";
        public const string PassOutline = "MmdOutline";
        public const string PassShadowCaster = "ShadowCaster";
        public const string PassDepthOnly = "DepthOnly";

        // Cached Shader Property IDs
        public static readonly int BaseMapId = Shader.PropertyToID(BaseMapName);
        public static readonly int SphereMapId = Shader.PropertyToID(SphereMapName);
        public static readonly int ToonMapId = Shader.PropertyToID(ToonMapName);
        public static readonly int MetallicGlossMapId = Shader.PropertyToID(MetallicGlossMapName);
        public static readonly int BumpMapId = Shader.PropertyToID(BumpMapName);
        public static readonly int OcclusionMapId = Shader.PropertyToID(OcclusionMapName);

        public static readonly int BaseColorId = Shader.PropertyToID(BaseColorName);
        public static readonly int AmbientColorId = Shader.PropertyToID(AmbientColorName);
        public static readonly int SpecularColorId = Shader.PropertyToID(SpecularColorName);
        public static readonly int SpecularPowerId = Shader.PropertyToID(SpecularPowerName);
        public static readonly int SphereModeId = Shader.PropertyToID(SphereModeName);
        public static readonly int SphereIntensityId = Shader.PropertyToID(SphereIntensityName);
        public static readonly int UseToonId = Shader.PropertyToID(UseToonName);

        public static readonly int ShadowColorId = Shader.PropertyToID(ShadowColorName);
        public static readonly int ShadowColorStrengthId = Shader.PropertyToID(ShadowColorStrengthName);
        public static readonly int ShadowStepId = Shader.PropertyToID(ShadowStepName);
        public static readonly int ShadowFeatherId = Shader.PropertyToID(ShadowFeatherName);
        public static readonly int RimColorId = Shader.PropertyToID(RimColorName);
        public static readonly int RimIntensityId = Shader.PropertyToID(RimIntensityName);
        public static readonly int RimPowerId = Shader.PropertyToID(RimPowerName);
        public static readonly int RimFeatherId = Shader.PropertyToID(RimFeatherName);
        public static readonly int RimLightMaskId = Shader.PropertyToID(RimLightMaskName);
        public static readonly int LightMaxLimitId = Shader.PropertyToID(LightMaxLimitName);

        public static readonly int MetallicId = Shader.PropertyToID(MetallicName);
        public static readonly int SmoothnessId = Shader.PropertyToID(SmoothnessName);
        public static readonly int BumpScaleId = Shader.PropertyToID(BumpScaleName);
        public static readonly int OcclusionStrengthId = Shader.PropertyToID(OcclusionStrengthName);
        public static readonly int EmissionColorId = Shader.PropertyToID(EmissionColorName);
        public static readonly int SpecularHighlightsId = Shader.PropertyToID(SpecularHighlightsName);
        public static readonly int EnvironmentReflectionsId = Shader.PropertyToID(EnvironmentReflectionsName);

        public static readonly int EdgeEnableId = Shader.PropertyToID(EdgeEnableName);
        public static readonly int EdgeColorId = Shader.PropertyToID(EdgeColorName);
        public static readonly int EdgeWidthId = Shader.PropertyToID(EdgeWidthName);
        public static readonly int EdgeWidthScaleId = Shader.PropertyToID(EdgeWidthScaleName);
        public static readonly int EdgeZOffsetId = Shader.PropertyToID(EdgeZOffsetName);

        public static readonly int LightIntensityScaleId = Shader.PropertyToID(LightIntensityScaleName);
        public static readonly int SceneAmbientInfluenceId = Shader.PropertyToID(SceneAmbientInfluenceName);
        public static readonly int ReceiveShadowsId = Shader.PropertyToID(ReceiveShadowsName);
        public static readonly int CastShadowsId = Shader.PropertyToID(CastShadowsName);
        public static readonly int SurfaceId = Shader.PropertyToID(SurfaceName);
        public static readonly int CullId = Shader.PropertyToID(CullName);
        public static readonly int CutoffId = Shader.PropertyToID(CutoffName);
        public static readonly int SrcBlendId = Shader.PropertyToID(SrcBlendName);
        public static readonly int DstBlendId = Shader.PropertyToID(DstBlendName);
        public static readonly int SrcBlendAlphaId = Shader.PropertyToID(SrcBlendAlphaName);
        public static readonly int DstBlendAlphaId = Shader.PropertyToID(DstBlendAlphaName);
        public static readonly int ZWriteId = Shader.PropertyToID(ZWriteName);
        public static readonly int AddPrecomputedVelocityId = Shader.PropertyToID(AddPrecomputedVelocityName);

        public static readonly int TextureMulId = Shader.PropertyToID(TextureMulName);
        public static readonly int TextureAddId = Shader.PropertyToID(TextureAddName);
        public static readonly int SphereMulId = Shader.PropertyToID(SphereMulName);
        public static readonly int SphereAddId = Shader.PropertyToID(SphereAddName);
        public static readonly int ToonMulId = Shader.PropertyToID(ToonMulName);
        public static readonly int ToonAddId = Shader.PropertyToID(ToonAddName);

        public static Color ToShaderColor(Vector4 srgb)
        {
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
                return new Color(ToLinear(srgb.x), ToLinear(srgb.y), ToLinear(srgb.z), srgb.w);
            return new Color(srgb.x, srgb.y, srgb.z, srgb.w);
        }

        public static Color ToShaderColor(Vector3 srgb)
        {
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
                return new Color(ToLinear(srgb.x), ToLinear(srgb.y), ToLinear(srgb.z), 1f);
            return new Color(srgb.x, srgb.y, srgb.z, 1f);
        }

        static float ToLinear(float v) => v <= 0f ? 0f : Mathf.GammaToLinearSpace(v);

        public static void SetKeyword(Material mat, string keyword, bool enabled)
        {
            if (enabled)
                mat.EnableKeyword(keyword);
            else
                mat.DisableKeyword(keyword);
        }

        /// <summary>
        /// Applies surface blend/zwrite/renderQueue/keywords to a material according to the chosen mode.
        /// Only touches properties supported by the material's shader.
        /// </summary>
        public static void ApplySurfaceMode(Material mat, MmdSurfaceMode mode, bool transparentZWrite, int queueOffset = 0, bool updateRenderQueue = true)
        {
            if (!mat)
                return;

            if (mat.HasProperty(SurfaceId))
                mat.SetFloat(SurfaceId, (float)mode);

            bool zWrite;
            bool alphaClip;
            switch (mode)
            {
                case MmdSurfaceMode.Cutout:
                    SetBlend(mat, BlendMode.One, BlendMode.Zero, BlendMode.One, BlendMode.Zero);
                    zWrite = true;
                    alphaClip = true;
                    mat.SetOverrideTag("RenderType", "TransparentCutout");
                    if (updateRenderQueue)
                        mat.renderQueue = (int)RenderQueue.AlphaTest + queueOffset;
                    break;
                case MmdSurfaceMode.Transparent:
                    SetBlend(mat, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, BlendMode.One, BlendMode.OneMinusSrcAlpha);
                    zWrite = transparentZWrite;
                    alphaClip = false;
                    mat.SetOverrideTag("RenderType", "Transparent");
                    if (updateRenderQueue)
                        mat.renderQueue = (int)RenderQueue.Transparent + queueOffset;
                    break;
                default:
                    SetBlend(mat, BlendMode.One, BlendMode.Zero, BlendMode.One, BlendMode.Zero);
                    zWrite = true;
                    alphaClip = false;
                    mat.SetOverrideTag("RenderType", "Opaque");
                    if (updateRenderQueue)
                        mat.renderQueue = (int)RenderQueue.Geometry + queueOffset;
                    break;
            }

            if (mat.HasProperty(ZWriteId))
                mat.SetFloat(ZWriteId, zWrite ? 1f : 0f);
            SetKeyword(mat, KeywordAlphaTest, alphaClip);
        }

        public static void SetBlend(Material mat, BlendMode src, BlendMode dst, BlendMode srcAlpha, BlendMode dstAlpha)
        {
            if (mat.HasProperty(SrcBlendId)) mat.SetFloat(SrcBlendId, (float)src);
            if (mat.HasProperty(DstBlendId)) mat.SetFloat(DstBlendId, (float)dst);
            if (mat.HasProperty(SrcBlendAlphaId)) mat.SetFloat(SrcBlendAlphaId, (float)srcAlpha);
            if (mat.HasProperty(DstBlendAlphaId)) mat.SetFloat(DstBlendAlphaId, (float)dstAlpha);
        }

        /// <summary>
        /// Synchronizes keywords and pass enable flags from the material's current property values.
        /// For custom shaders that do not declare a given MMD toggle property, the corresponding
        /// pass override is reset to enabled so imported state never suppresses custom shader passes.
        /// </summary>
        public static void SyncMaterialState(Material mat, bool forceKeepOutlinePass = false)
        {
            if (!mat)
                return;

            // Shadow receiving keyword
            if (mat.HasProperty(ReceiveShadowsId))
                SetKeyword(mat, KeywordReceiveShadowsOff, mat.GetFloat(ReceiveShadowsId) <= 0.5f);
            else
                mat.DisableKeyword(KeywordReceiveShadowsOff);

            // ShadowCaster pass: disable only if shader explicitly supports _CastShadows and it is off.
            if (mat.HasProperty(CastShadowsId))
                mat.SetShaderPassEnabled(PassShadowCaster, mat.GetFloat(CastShadowsId) > 0.5f);
            else
                mat.SetShaderPassEnabled(PassShadowCaster, true);

            // Outline (MmdOutline) pass: disable only if shader explicitly supports _EdgeEnable and it is off.
            if (mat.HasProperty(EdgeEnableId))
            {
                bool outlineActive = forceKeepOutlinePass || mat.GetFloat(EdgeEnableId) > 0.5f;
                mat.SetShaderPassEnabled(PassOutline, outlineActive);
            }
            else
            {
                mat.SetShaderPassEnabled(PassOutline, true);
            }

            // DepthOnly pass matches ZWrite when shader declares _ZWrite
            if (mat.HasProperty(ZWriteId))
                mat.SetShaderPassEnabled(PassDepthOnly, mat.GetFloat(ZWriteId) > 0.5f);
            else
                mat.SetShaderPassEnabled(PassDepthOnly, true);

            // Precomputed velocity keyword
            if (mat.HasProperty(AddPrecomputedVelocityId))
                SetKeyword(mat, KeywordAddPrecomputedVelocity, mat.GetFloat(AddPrecomputedVelocityId) > 0.5f);

            // Optional PBR map & reflection keywords (MMD/Lit)
            SetKeyword(mat, KeywordNormalMap, mat.HasProperty(BumpMapId) && mat.GetTexture(BumpMapId) != null);
            SetKeyword(mat, KeywordMetallicSpecGlossMap, mat.HasProperty(MetallicGlossMapId) && mat.GetTexture(MetallicGlossMapId) != null);
            SetKeyword(mat, KeywordOcclusionMap, mat.HasProperty(OcclusionMapId) && mat.GetTexture(OcclusionMapId) != null);
            SetKeyword(mat, KeywordSpecularHighlightsOff, mat.HasProperty(SpecularHighlightsId) && mat.GetFloat(SpecularHighlightsId) <= 0.5f);
            SetKeyword(mat, KeywordEnvironmentReflectionsOff, mat.HasProperty(EnvironmentReflectionsId) && mat.GetFloat(EnvironmentReflectionsId) <= 0.5f);
        }

        /// <summary>
        /// Restores default shader pass enablement when detaching from MMD shaders.
        /// </summary>
        public static void ResetPassOverrides(Material mat)
        {
            if (!mat)
                return;
            mat.SetShaderPassEnabled(PassOutline, true);
            mat.SetShaderPassEnabled(PassShadowCaster, true);
            mat.SetShaderPassEnabled(PassDepthOnly, true);
        }
    }
}
