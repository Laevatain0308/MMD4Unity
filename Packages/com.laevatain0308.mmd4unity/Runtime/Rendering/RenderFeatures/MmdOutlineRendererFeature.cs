using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace MMD.Runtime.Rendering
{
    /// <summary>
    /// Lightweight URP Render Graph feature that batches MMD "MmdOutline" passes separately
    /// from UniversalForward so Forward and Outline draws do not interleave and break SRP Batcher.
    /// Opt-in: add to a URP UniversalRendererData asset when MMD outlines are desired.
    /// </summary>
    public sealed class MmdOutlineRendererFeature : ScriptableRendererFeature
    {
        [Serializable]
        public sealed class Settings
        {
            [Tooltip("Layers eligible to render MMD outlines.")]
            public LayerMask layerMask = ~0;

            [Tooltip("Also draw outlines for transparent MMD materials after transparent rendering.")]
            public bool renderTransparentOutlines = false;
        }

        public Settings settings = new Settings();

        MmdOutlinePass opaquePass;
        MmdOutlinePass transparentPass;

        public override void Create()
        {
            opaquePass = new MmdOutlinePass("MMD Outline (Opaque)", RenderPassEvent.AfterRenderingOpaques, RenderQueueRange.opaque);
            transparentPass = new MmdOutlinePass("MMD Outline (Transparent)", RenderPassEvent.AfterRenderingTransparents, RenderQueueRange.transparent);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (renderingData.cameraData.cameraType == CameraType.Reflection)
                return;

            opaquePass.Setup(settings.layerMask);
            renderer.EnqueuePass(opaquePass);

            if (settings.renderTransparentOutlines)
            {
                transparentPass.Setup(settings.layerMask);
                renderer.EnqueuePass(transparentPass);
            }
        }

        sealed class MmdOutlinePass : ScriptableRenderPass
        {
            static readonly ShaderTagId OutlineTag = new ShaderTagId(MmdShaderProperties.PassOutline);

            readonly RenderQueueRange queueRange;
            readonly bool isTransparent;
            FilteringSettings filtering;

            class PassData
            {
                public RendererListHandle rendererList;
            }

            public MmdOutlinePass(string profilerTag, RenderPassEvent passEvent, RenderQueueRange range)
            {
                profilingSampler = new ProfilingSampler(profilerTag);
                renderPassEvent = passEvent;
                queueRange = range;
                isTransparent = range == RenderQueueRange.transparent;
                filtering = new FilteringSettings(queueRange);
            }

            public void Setup(LayerMask layerMask)
            {
                filtering = new FilteringSettings(queueRange, layerMask);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var cameraData = frameData.Get<UniversalCameraData>();
                var renderingData = frameData.Get<UniversalRenderingData>();
                var lightData = frameData.Get<UniversalLightData>();
                var resourceData = frameData.Get<UniversalResourceData>();

                var sorting = isTransparent ? SortingCriteria.CommonTransparent : cameraData.defaultOpaqueSortFlags;
                var drawingSettings = RenderingUtils.CreateDrawingSettings(OutlineTag, renderingData, cameraData, lightData, sorting);
                var listParams = new RendererListParams(renderingData.cullResults, drawingSettings, filtering);

                using var builder = renderGraph.AddRasterRenderPass<PassData>(profilingSampler.name, out var passData, profilingSampler);
                builder.UseAllGlobalTextures(true);
                passData.rendererList = renderGraph.CreateRendererList(listParams);
                builder.UseRendererList(passData.rendererList);
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);
                if (resourceData.activeDepthTexture.IsValid())
                    builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.ReadWrite);
                if (resourceData.mainShadowsTexture.IsValid())
                    builder.UseTexture(resourceData.mainShadowsTexture, AccessFlags.Read);

                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                {
                    context.cmd.DrawRendererList(data.rendererList);
                });
            }
        }
    }
}
