using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace MMD.Runtime.Rendering
{
    /// <summary>
    /// Ultra-lightweight URP Render Graph feature that requests URP's built-in Depth or
    /// DepthNormals prepass before opaque rendering so custom shaders (e.g. screen-space rim
    /// lights, hair shadows, depth-normal effects) can sample _CameraDepthTexture and
    /// _CameraNormalsTexture without adding any extra render pass overhead.
    /// </summary>
    [DisallowMultipleRendererFeature]
    public sealed class MmdDepthNormalsRendererFeature : ScriptableRendererFeature
    {
        public enum DepthOutputMode
        {
            DepthOnly = 0,
            DepthNormals = 1
        }

        [Serializable]
        public sealed class Settings
        {
            [Tooltip("DepthOnly requests _CameraDepthTexture; DepthNormals requests both _CameraDepthTexture and _CameraNormalsTexture.")]
            public DepthOutputMode outputMode = DepthOutputMode.DepthNormals;

            [Tooltip("When the prepass textures must be ready. BeforeRenderingOpaques makes them available to all opaque and transparent shaders.")]
            public RenderPassEvent injectionPoint = RenderPassEvent.BeforeRenderingOpaques;
        }

        public Settings settings = new Settings();

        DepthNormalsRequestPass pass;

        public override void Create()
        {
            pass = new DepthNormalsRequestPass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (renderingData.cameraData.cameraType == CameraType.Reflection)
                return;

            pass.renderPassEvent = settings.injectionPoint;
            pass.Setup(settings.outputMode);
            renderer.EnqueuePass(pass);
        }

        sealed class DepthNormalsRequestPass : ScriptableRenderPass
        {
            public void Setup(DepthOutputMode mode)
            {
                switch (mode)
                {
                    case DepthOutputMode.DepthOnly:
                        ConfigureInput(ScriptableRenderPassInput.Depth);
                        break;
                    case DepthOutputMode.DepthNormals:
                        ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
                        break;
                }
            }

            // Intentional no-op: URP UniversalRenderer inspects pass.input via ConfigureInput()
            // and automatically schedules its built-in DepthOnly / DepthNormalOnly prepass.
            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
            }
        }
    }
}
