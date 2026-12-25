using System;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using MMD.Runtime.Rendering;

namespace MMD.Editor.Inspectors
{
    /// <summary>
    /// URP-styled Material Inspector shared across all built-in MMD shaders
    /// (MMD/Classic, MMD/Stylized Toon, MMD/Lit, MMD/Unlit).
    /// Dynamically displays only sections supported by the active shader.
    /// </summary>
    public sealed class MmdShaderGUI : ShaderGUI
    {
        [Flags]
        enum Expandable
        {
            SurfaceOptions = 1 << 0,
            SurfaceInputs = 1 << 1,
            ToonAndSphere = 1 << 2,
            RimLight = 1 << 3,
            Outline = 1 << 4,
            Lighting = 1 << 5,
            Advanced = 1 << 6
        }

        enum RenderFace
        {
            Front = 2,
            Back = 1,
            Both = 0
        }

        static class Styles
        {
            public static readonly GUIContent SurfaceOptions = EditorGUIUtility.TrTextContent("Surface Options", "Controls how URP renders this MMD material.");
            public static readonly GUIContent SurfaceInputs = EditorGUIUtility.TrTextContent("Surface Inputs", "Base surface textures and parameters.");
            public static readonly GUIContent ToonAndSphere = EditorGUIUtility.TrTextContent("Toon & Sphere", "MMD Toon ramp LUT, stylized shadow ramp, and MatCap / SubTexture sphere mapping.");
            public static readonly GUIContent SphereOnly = EditorGUIUtility.TrTextContent("Sphere Map", "MatCap / SubTexture sphere mapping from PMX.");
            public static readonly GUIContent RimLight = EditorGUIUtility.TrTextContent("Rim Light", "View-dependent directional Fresnel rim light.");
            public static readonly GUIContent Outline = EditorGUIUtility.TrTextContent("Outline", "Inverted-hull MMD contour edge pass (requires MmdOutlineRendererFeature on URP Renderer).");
            public static readonly GUIContent Lighting = EditorGUIUtility.TrTextContent("Lighting", "MMD lighting calibration, scene ambient blend, and irradiance limits.");
            public static readonly GUIContent Advanced = EditorGUIUtility.TrTextContent("Advanced Options", "Queue, instancing, and GPU skinning motion vector settings.");

            public static readonly GUIContent SurfaceMode = EditorGUIUtility.TrTextContent("Surface Type", "Opaque, Cutout (AlphaTest), or Transparent (AlphaBlend).");
            public static readonly GUIContent RenderFace = EditorGUIUtility.TrTextContent("Render Face", "Front (back-face culled), Back, or Both (double-sided).");
            public static readonly GUIContent ZWrite = EditorGUIUtility.TrTextContent("Depth Write", "Controls whether pixels write to the depth buffer.");
            public static readonly GUIContent Cutoff = EditorGUIUtility.TrTextContent("Threshold", "Alpha clipping threshold for Cutout surfaces.");
            public static readonly GUIContent CastShadows = EditorGUIUtility.TrTextContent("Cast Shadows", "Enables or disables the ShadowCaster pass for this material.");
            public static readonly GUIContent ReceiveShadows = EditorGUIUtility.TrTextContent("Receive Shadows", "Controls whether URP realtime shadows affect this surface.");
            public static readonly GUIContent SpecularHighlights = EditorGUIUtility.TrTextContent("Specular Highlights", "Enables direct light specular reflections.");
            public static readonly GUIContent EnvironmentReflections = EditorGUIUtility.TrTextContent("Environment Reflections", "Enables reflection probes and skybox specular IBL.");

            public static readonly GUIContent BaseMap = EditorGUIUtility.TrTextContent("Base Map", "Main diffuse texture and diffuse tint (PMX Diffuse).");
            public static readonly GUIContent AmbientColor = EditorGUIUtility.TrTextContent("Ambient Color", "PMX Ambient color.");
            public static readonly GUIContent SpecularColor = EditorGUIUtility.TrTextContent("Specular Color", "PMX Specular highlight color.");
            public static readonly GUIContent SpecularPower = EditorGUIUtility.TrTextContent("Specular Power", "Blinn-Phong specular exponent (PMX Power).");

            public static readonly GUIContent MetallicMap = EditorGUIUtility.TrTextContent("Metallic Map", "Metallic (R) and Smoothness (A) texture.");
            public static readonly GUIContent Metallic = EditorGUIUtility.TrTextContent("Metallic", "Controls metallic response (0 = dielectric, 1 = metal).");
            public static readonly GUIContent Smoothness = EditorGUIUtility.TrTextContent("Smoothness", "Controls microsurface smoothness.");
            public static readonly GUIContent NormalMap = EditorGUIUtility.TrTextContent("Normal Map", "Tangent-space normal map (falls back to screen-space derivatives on PMX meshes).");
            public static readonly GUIContent OcclusionMap = EditorGUIUtility.TrTextContent("Occlusion", "Ambient occlusion map (G channel).");
            public static readonly GUIContent EmissionColor = EditorGUIUtility.TrTextContent("Emission Color", "Self-illumination HDR color.");

            public static readonly GUIContent UseToon = EditorGUIUtility.TrTextContent("Use Toon", "Enables Toon LUT shading.");
            public static readonly GUIContent ToonMap = EditorGUIUtility.TrTextContent("Toon Map", "Vertical gradient Toon texture (top = lit, bottom = shadow).");
            public static readonly GUIContent ShadowColor = EditorGUIUtility.TrTextContent("Shadow Tint", "Stylized anime shadow tint color.");
            public static readonly GUIContent ShadowColorStrength = EditorGUIUtility.TrTextContent("Shadow Tint Strength", "Blend strength of the stylized shadow tint.");
            public static readonly GUIContent ShadowStep = EditorGUIUtility.TrTextContent("Shadow Threshold", "N·L cutoff threshold for the cel-shading step.");
            public static readonly GUIContent ShadowFeather = EditorGUIUtility.TrTextContent("Shadow Feather", "Softness width around the shadow threshold.");

            public static readonly GUIContent SphereMode = EditorGUIUtility.TrTextContent("Sphere Mode", "Off, Multiply (MatCap), Add (MatCap), or SubTexture (Extra UV1).");
            public static readonly GUIContent SphereMap = EditorGUIUtility.TrTextContent("Sphere Map", "Sphere / MatCap / SubTexture map.");
            public static readonly GUIContent SphereIntensity = EditorGUIUtility.TrTextContent("Sphere Intensity", "Strength of Sphere Map contribution in PBR shading.");

            public static readonly GUIContent RimColor = EditorGUIUtility.TrTextContent("Rim Color", "Tint color of the Fresnel rim light.");
            public static readonly GUIContent RimIntensity = EditorGUIUtility.TrTextContent("Rim Intensity", "Intensity of the rim light (0 disables rim).");
            public static readonly GUIContent RimPower = EditorGUIUtility.TrTextContent("Rim Power", "Fresnel falloff exponent (higher = narrower silhouette edge).");
            public static readonly GUIContent RimFeather = EditorGUIUtility.TrTextContent("Rim Feather", "Edge softness of the rim band.");
            public static readonly GUIContent RimLightMask = EditorGUIUtility.TrTextContent("Light Direction Mask", "Restricts rim light toward the main light side.");

            public static readonly GUIContent EdgeEnable = EditorGUIUtility.TrTextContent("Enable Outline", "Toggles the MmdOutline pass (rendered when MmdOutlineRendererFeature is added to the URP Renderer).");
            public static readonly GUIContent EdgeColor = EditorGUIUtility.TrTextContent("Outline Color", "PMX Edge color and opacity.");
            public static readonly GUIContent EdgeWidth = EditorGUIUtility.TrTextContent("Outline Width", "PMX Edge size (multiplied by vertex edgeScale).");
            public static readonly GUIContent EdgeWidthScale = EditorGUIUtility.TrTextContent("Outline Scale", "Global width multiplier for tuning line thickness.");
            public static readonly GUIContent EdgeZOffset = EditorGUIUtility.TrTextContent("Outline Z-Offset", "View-space depth push-back to prevent dirty inner outlines around mouth, nose, and eyelids.");

            public static readonly GUIContent LightScale = EditorGUIUtility.TrTextContent("Light Scale", "Scales URP light intensity to match MMD lighting calibration.");
            public static readonly GUIContent SceneAmbient = EditorGUIUtility.TrTextContent("Scene Ambient Blend", "Blends Unity SH / Skybox ambient into PMX ambient color.");
            public static readonly GUIContent LightMaxLimit = EditorGUIUtility.TrTextContent("Light Max Limit", "Caps combined irradiance to prevent anime washout under bright lights.");
            public static readonly GUIContent PrecomputedVelocity = EditorGUIUtility.TrTextContent("Precomputed Velocity", "Uses MmdGpuSkin TEXCOORD5 velocity stream in MotionVectors pass.");
        }

        MaterialHeaderScopeList scopeList;
        Shader registeredShader;
        MaterialEditor editor;

        MaterialProperty baseMap, baseColor, ambientColor, specularColor, specularPower;
        MaterialProperty metallicGlossMap, metallic, smoothness, bumpMap, bumpScale, occlusionMap, occlusionStrength, emissionColor;
        MaterialProperty sphereMap, sphereMode, sphereIntensity, toonMap, useToon;
        MaterialProperty shadowColor, shadowColorStrength, shadowStep, shadowFeather;
        MaterialProperty rimColor, rimIntensity, rimPower, rimFeather, rimLightMask;
        MaterialProperty edgeEnable, edgeColor, edgeWidth, edgeWidthScale, edgeZOffset;
        MaterialProperty lightScale, sceneAmbient, lightMaxLimit, receiveShadows, castShadows, specularHighlights, environmentReflections;
        MaterialProperty surface, cull, cutoff, zWrite, precomputedVelocity;

        void FindProperties(MaterialProperty[] props)
        {
            baseMap = FindProperty(MmdShaderProperties.BaseMapName, props, false);
            baseColor = FindProperty(MmdShaderProperties.BaseColorName, props, false);
            ambientColor = FindProperty(MmdShaderProperties.AmbientColorName, props, false);
            specularColor = FindProperty(MmdShaderProperties.SpecularColorName, props, false);
            specularPower = FindProperty(MmdShaderProperties.SpecularPowerName, props, false);

            metallicGlossMap = FindProperty(MmdShaderProperties.MetallicGlossMapName, props, false);
            metallic = FindProperty(MmdShaderProperties.MetallicName, props, false);
            smoothness = FindProperty(MmdShaderProperties.SmoothnessName, props, false);
            bumpMap = FindProperty(MmdShaderProperties.BumpMapName, props, false);
            bumpScale = FindProperty(MmdShaderProperties.BumpScaleName, props, false);
            occlusionMap = FindProperty(MmdShaderProperties.OcclusionMapName, props, false);
            occlusionStrength = FindProperty(MmdShaderProperties.OcclusionStrengthName, props, false);
            emissionColor = FindProperty(MmdShaderProperties.EmissionColorName, props, false);

            sphereMap = FindProperty(MmdShaderProperties.SphereMapName, props, false);
            sphereMode = FindProperty(MmdShaderProperties.SphereModeName, props, false);
            sphereIntensity = FindProperty(MmdShaderProperties.SphereIntensityName, props, false);
            toonMap = FindProperty(MmdShaderProperties.ToonMapName, props, false);
            useToon = FindProperty(MmdShaderProperties.UseToonName, props, false);

            shadowColor = FindProperty(MmdShaderProperties.ShadowColorName, props, false);
            shadowColorStrength = FindProperty(MmdShaderProperties.ShadowColorStrengthName, props, false);
            shadowStep = FindProperty(MmdShaderProperties.ShadowStepName, props, false);
            shadowFeather = FindProperty(MmdShaderProperties.ShadowFeatherName, props, false);

            rimColor = FindProperty(MmdShaderProperties.RimColorName, props, false);
            rimIntensity = FindProperty(MmdShaderProperties.RimIntensityName, props, false);
            rimPower = FindProperty(MmdShaderProperties.RimPowerName, props, false);
            rimFeather = FindProperty(MmdShaderProperties.RimFeatherName, props, false);
            rimLightMask = FindProperty(MmdShaderProperties.RimLightMaskName, props, false);

            edgeEnable = FindProperty(MmdShaderProperties.EdgeEnableName, props, false);
            edgeColor = FindProperty(MmdShaderProperties.EdgeColorName, props, false);
            edgeWidth = FindProperty(MmdShaderProperties.EdgeWidthName, props, false);
            edgeWidthScale = FindProperty(MmdShaderProperties.EdgeWidthScaleName, props, false);
            edgeZOffset = FindProperty(MmdShaderProperties.EdgeZOffsetName, props, false);

            lightScale = FindProperty(MmdShaderProperties.LightIntensityScaleName, props, false);
            sceneAmbient = FindProperty(MmdShaderProperties.SceneAmbientInfluenceName, props, false);
            lightMaxLimit = FindProperty(MmdShaderProperties.LightMaxLimitName, props, false);
            receiveShadows = FindProperty(MmdShaderProperties.ReceiveShadowsName, props, false);
            castShadows = FindProperty(MmdShaderProperties.CastShadowsName, props, false);
            specularHighlights = FindProperty(MmdShaderProperties.SpecularHighlightsName, props, false);
            environmentReflections = FindProperty(MmdShaderProperties.EnvironmentReflectionsName, props, false);

            surface = FindProperty(MmdShaderProperties.SurfaceName, props, false);
            cull = FindProperty(MmdShaderProperties.CullName, props, false);
            cutoff = FindProperty(MmdShaderProperties.CutoffName, props, false);
            zWrite = FindProperty(MmdShaderProperties.ZWriteName, props, false);
            precomputedVelocity = FindProperty(MmdShaderProperties.AddPrecomputedVelocityName, props, false);
        }

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            if (materialEditor == null)
                throw new ArgumentNullException(nameof(materialEditor));

            editor = materialEditor;
            var material = materialEditor.target as Material;
            FindProperties(properties);

            var currentShader = material ? material.shader : null;
            if (scopeList == null || registeredShader != currentShader)
            {
                RegisterHeaders();
                registeredShader = currentShader;
            }

            scopeList.DrawHeaders(materialEditor, material);
        }

        void RegisterHeaders()
        {
            scopeList = new MaterialHeaderScopeList(uint.MaxValue & ~(uint)Expandable.Advanced);
            scopeList.RegisterHeaderScope(Styles.SurfaceOptions, (uint)Expandable.SurfaceOptions, DrawSurfaceOptions);
            scopeList.RegisterHeaderScope(Styles.SurfaceInputs, (uint)Expandable.SurfaceInputs, DrawSurfaceInputs);

            bool hasToon = useToon != null || shadowColor != null;
            bool hasSphere = sphereMode != null || sphereMap != null;
            if (hasToon || hasSphere)
                scopeList.RegisterHeaderScope(hasToon ? Styles.ToonAndSphere : Styles.SphereOnly, (uint)Expandable.ToonAndSphere, DrawToonAndSphere);

            if (rimIntensity != null)
                scopeList.RegisterHeaderScope(Styles.RimLight, (uint)Expandable.RimLight, DrawRimLight);

            if (edgeEnable != null)
                scopeList.RegisterHeaderScope(Styles.Outline, (uint)Expandable.Outline, DrawOutline);

            if (lightScale != null || sceneAmbient != null || lightMaxLimit != null)
                scopeList.RegisterHeaderScope(Styles.Lighting, (uint)Expandable.Lighting, DrawLighting);

            scopeList.RegisterHeaderScope(Styles.Advanced, (uint)Expandable.Advanced, DrawAdvanced);
        }

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            if (!material)
                return;
            MmdShaderProperties.SyncMaterialState(material);
        }

        public override void ValidateMaterial(Material material)
        {
            if (!material)
                return;
            MmdShaderProperties.SyncMaterialState(material);
        }

        void ApplyToTargets(Action<Material> action)
        {
            foreach (var obj in editor.targets)
                if (obj is Material mat)
                    action(mat);
        }

        void DrawSurfaceOptions(Material material)
        {
            if (surface != null)
            {
                EditorGUI.showMixedValue = surface.hasMixedValue;
                EditorGUI.BeginChangeCheck();
                var mode = (MmdSurfaceMode)EditorGUILayout.EnumPopup(Styles.SurfaceMode, (MmdSurfaceMode)Mathf.RoundToInt(surface.floatValue));
                if (EditorGUI.EndChangeCheck())
                {
                    editor.RegisterPropertyChangeUndo(Styles.SurfaceMode.text);
                    surface.floatValue = (float)mode;
                    ApplyToTargets(m =>
                    {
                        bool zw = mode != MmdSurfaceMode.Transparent;
                        MmdShaderProperties.ApplySurfaceMode(m, mode, zw, 0, updateRenderQueue: true);
                        MmdShaderProperties.SyncMaterialState(m);
                    });
                }
                EditorGUI.showMixedValue = false;
            }

            if (cull != null)
            {
                EditorGUI.showMixedValue = cull.hasMixedValue;
                EditorGUI.BeginChangeCheck();
                var face = (RenderFace)EditorGUILayout.EnumPopup(Styles.RenderFace, (RenderFace)Mathf.RoundToInt(cull.floatValue));
                if (EditorGUI.EndChangeCheck())
                {
                    editor.RegisterPropertyChangeUndo(Styles.RenderFace.text);
                    cull.floatValue = (float)face;
                }
                EditorGUI.showMixedValue = false;
            }

            if (zWrite != null)
            {
                EditorGUI.BeginChangeCheck();
                DrawToggle(Styles.ZWrite, zWrite);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }

            if (cutoff != null && surface != null && Mathf.RoundToInt(surface.floatValue) == (int)MmdSurfaceMode.Cutout)
            {
                EditorGUI.indentLevel++;
                editor.ShaderProperty(cutoff, Styles.Cutoff);
                EditorGUI.indentLevel--;
            }

            if (castShadows != null)
            {
                EditorGUI.BeginChangeCheck();
                DrawToggle(Styles.CastShadows, castShadows);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }

            if (receiveShadows != null)
            {
                EditorGUI.BeginChangeCheck();
                DrawToggle(Styles.ReceiveShadows, receiveShadows);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }

            if (specularHighlights != null)
            {
                EditorGUI.BeginChangeCheck();
                DrawToggle(Styles.SpecularHighlights, specularHighlights);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }

            if (environmentReflections != null)
            {
                EditorGUI.BeginChangeCheck();
                DrawToggle(Styles.EnvironmentReflections, environmentReflections);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }
        }

        void DrawSurfaceInputs(Material material)
        {
            if (baseMap != null)
            {
                editor.TexturePropertySingleLine(Styles.BaseMap, baseMap, baseColor);
                editor.TextureScaleOffsetProperty(baseMap);
            }
            else if (baseColor != null)
            {
                editor.ShaderProperty(baseColor, Styles.BaseMap);
            }

            if (ambientColor != null)
                editor.ShaderProperty(ambientColor, Styles.AmbientColor);
            if (specularColor != null)
                editor.ShaderProperty(specularColor, Styles.SpecularColor);
            if (specularPower != null)
                editor.ShaderProperty(specularPower, Styles.SpecularPower);

            // PBR Surface Inputs (MMD/Lit)
            if (metallicGlossMap != null || metallic != null)
            {
                bool hasMap = metallicGlossMap != null && metallicGlossMap.textureValue != null;
                EditorGUI.BeginChangeCheck();
                if (metallicGlossMap != null)
                    editor.TexturePropertySingleLine(Styles.MetallicMap, metallicGlossMap, hasMap ? null : metallic);
                else
                    editor.ShaderProperty(metallic, Styles.Metallic);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }
            if (smoothness != null)
                editor.ShaderProperty(smoothness, Styles.Smoothness);

            if (bumpMap != null)
            {
                EditorGUI.BeginChangeCheck();
                editor.TexturePropertySingleLine(Styles.NormalMap, bumpMap, bumpMap.textureValue != null ? bumpScale : null);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }

            if (occlusionMap != null)
            {
                EditorGUI.BeginChangeCheck();
                editor.TexturePropertySingleLine(Styles.OcclusionMap, occlusionMap, occlusionMap.textureValue != null ? occlusionStrength : null);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }

            if (emissionColor != null)
                editor.ShaderProperty(emissionColor, Styles.EmissionColor);
        }

        void DrawToonAndSphere(Material material)
        {
            if (useToon != null)
            {
                DrawToggle(Styles.UseToon, useToon);
                if (toonMap != null && (useToon.hasMixedValue || useToon.floatValue > 0.5f))
                {
                    EditorGUI.indentLevel++;
                    editor.TexturePropertySingleLine(Styles.ToonMap, toonMap);
                    EditorGUI.indentLevel--;
                }
            }

            if (shadowColor != null)
                editor.ShaderProperty(shadowColor, Styles.ShadowColor);
            if (shadowColorStrength != null)
                editor.ShaderProperty(shadowColorStrength, Styles.ShadowColorStrength);
            if (shadowStep != null)
                editor.ShaderProperty(shadowStep, Styles.ShadowStep);
            if (shadowFeather != null)
                editor.ShaderProperty(shadowFeather, Styles.ShadowFeather);

            if (sphereMode != null)
            {
                EditorGUI.showMixedValue = sphereMode.hasMixedValue;
                EditorGUI.BeginChangeCheck();
                var mode = (MmdSphereMode)EditorGUILayout.EnumPopup(Styles.SphereMode, (MmdSphereMode)Mathf.RoundToInt(sphereMode.floatValue));
                if (EditorGUI.EndChangeCheck())
                {
                    editor.RegisterPropertyChangeUndo(Styles.SphereMode.text);
                    sphereMode.floatValue = (float)mode;
                }
                EditorGUI.showMixedValue = false;

                if (sphereMode.hasMixedValue || mode != MmdSphereMode.Off)
                {
                    EditorGUI.indentLevel++;
                    if (sphereMap != null)
                        editor.TexturePropertySingleLine(Styles.SphereMap, sphereMap);
                    if (sphereIntensity != null)
                        editor.ShaderProperty(sphereIntensity, Styles.SphereIntensity);
                    EditorGUI.indentLevel--;
                }
            }
        }

        void DrawRimLight(Material material)
        {
            if (rimColor != null) editor.ShaderProperty(rimColor, Styles.RimColor);
            if (rimIntensity != null) editor.ShaderProperty(rimIntensity, Styles.RimIntensity);
            if (rimPower != null) editor.ShaderProperty(rimPower, Styles.RimPower);
            if (rimFeather != null) editor.ShaderProperty(rimFeather, Styles.RimFeather);
            if (rimLightMask != null) editor.ShaderProperty(rimLightMask, Styles.RimLightMask);
        }

        void DrawOutline(Material material)
        {
            if (edgeEnable == null)
                return;
            EditorGUI.BeginChangeCheck();
            DrawToggle(Styles.EdgeEnable, edgeEnable);
            if (EditorGUI.EndChangeCheck())
                ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));

            if (edgeEnable.hasMixedValue || edgeEnable.floatValue > 0.5f)
            {
                EditorGUI.indentLevel++;
                if (edgeColor != null) editor.ShaderProperty(edgeColor, Styles.EdgeColor);
                if (edgeWidth != null) editor.ShaderProperty(edgeWidth, Styles.EdgeWidth);
                if (edgeWidthScale != null) editor.ShaderProperty(edgeWidthScale, Styles.EdgeWidthScale);
                if (edgeZOffset != null) editor.ShaderProperty(edgeZOffset, Styles.EdgeZOffset);
                EditorGUI.indentLevel--;
            }
        }

        void DrawLighting(Material material)
        {
            if (lightScale != null)
                editor.ShaderProperty(lightScale, Styles.LightScale);
            if (sceneAmbient != null)
                editor.ShaderProperty(sceneAmbient, Styles.SceneAmbient);
            if (lightMaxLimit != null)
                editor.ShaderProperty(lightMaxLimit, Styles.LightMaxLimit);
        }

        void DrawAdvanced(Material material)
        {
            editor.RenderQueueField();
            editor.EnableInstancingField();
            if (precomputedVelocity != null)
            {
                EditorGUI.BeginChangeCheck();
                DrawToggle(Styles.PrecomputedVelocity, precomputedVelocity);
                if (EditorGUI.EndChangeCheck())
                    ApplyToTargets(m => MmdShaderProperties.SyncMaterialState(m));
            }
        }

        void DrawToggle(GUIContent label, MaterialProperty prop)
        {
            EditorGUI.showMixedValue = prop.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            bool value = EditorGUILayout.Toggle(label, prop.floatValue > 0.5f);
            if (EditorGUI.EndChangeCheck())
            {
                editor.RegisterPropertyChangeUndo(label.text);
                prop.floatValue = value ? 1f : 0f;
            }
            EditorGUI.showMixedValue = false;
        }
    }
}
