using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(MmdAnimator))]
    public sealed class MmdSkinnedMeshRenderer : MonoBehaviour
    {
        [SerializeField] Mesh mesh;
        [SerializeField] ComputeShader compute;
        [SerializeField] Transform root;
        [SerializeField] Transform[] overrides = Array.Empty<Transform>();
        [SerializeField] Material[] materials = Array.Empty<Material>();
        [SerializeField] float[] blendWeights = Array.Empty<float>();
        [SerializeField] Bounds box;
        [SerializeField] bool customBounds;
        public SkinQuality quality = SkinQuality.Auto;
        public bool updateWhenOffscreen, skinnedMotionVectors = true, forceCPU;
        public MotionVectorGenerationMode motionVectorGenerationMode = MotionVectorGenerationMode.Object;
        public ShadowCastingMode shadowCastingMode = ShadowCastingMode.On;
        public bool receiveShadows = true;
        public LightProbeUsage lightProbeUsage = LightProbeUsage.BlendProbes;
        public ReflectionProbeUsage reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
        public uint renderingLayerMask = 1;
        public int sortingOrder, sortingLayerID, rendererPriority;
        public bool forceRenderingOff;
        public LODGroup lodGroup;
        [Min(0)] public int lodIndex;

        MmdSkinData data;
        MmdGpuSkin gpu;
        MmdDeformer cpu;
        MmdAnimator source;
        MmdPose pose;
        MmdSkin.Rigid[] palette;
        float[] morphs;
        Color[] colors;
        MaterialPropertyBlock[] blocks;
        readonly Plane[] planes = new Plane[6];
        LODGroup cachedGroup;
        LOD[] lods;
        bool dirty, manualPose, hasMorph, hasUV, clearVelocity, resetHistory = true;
        int revision, activeQuality, renderedRevision = -1, previousFrame = -1, lastDraw = -1;
        Matrix4x4 lastMatrix, previousMatrix;
        Mesh output;
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        public MmdAnimator animator => source ? source : GetComponent<MmdAnimator>();
        public PmxAsset Model => animator.Model;
        public Transform rootBone
        {
            get => root ? root : transform; set => root = value;
        }
        public IReadOnlyList<Transform> bones
        {
            get => overrides.Length > 0 ? overrides : animator.Bones;
            set
            {
                if (value != null && value.Count != Model.bones.Length)
                    throw new ArgumentException("Bone count differs from PMX");
                overrides = value == null ? Array.Empty<Transform>() : new List<Transform>(value).ToArray();
                Invalidate();
            }
        }
        public Mesh sharedMesh
        {
            get => mesh;
            set
            {
                if (value == mesh)
                    return;
                if (value && !Compatible(value))
                    throw new ArgumentException("Expected a readable mesh with matching PMX topology and bind poses");
                DisposeResources();
                mesh = value;
                Invalidate();
            }
        }
        public Material[] sharedMaterials
        {
            get => (Material[])materials.Clone();
            set => materials = value == null ? Array.Empty<Material>() : (Material[])value.Clone();
        }
        public Material sharedMaterial
        {
            get => materials.Length == 0 ? null : materials[0];
            set
            {
                if (materials.Length == 0)
                    materials = new Material[1];
                materials[0] = value;
            }
        }
        public bool gpuSkinning => !forceCPU && compute && SystemInfo.supportsComputeShaders;
        public int skinningDispatches
        {
            get; private set;
        }
        public bool isVisible => lastDraw >= 0 && Time.frameCount - lastDraw <= 1;
        public Bounds localBounds
        {
            get => customBounds ? box : mesh ? new Bounds(mesh.bounds.center, mesh.bounds.size * 1.5f) : default;
            set
            {
                box = value;
                customBounds = true;
            }
        }
        public void ResetLocalBounds() => customBounds = false;
        public Bounds bounds
        {
            get
            {
                var b = localBounds;
                var m = rootBone.localToWorldMatrix;
                var e = b.extents;
                var x = m.MultiplyVector(new Vector3(e.x, 0, 0));
                var y = m.MultiplyVector(new Vector3(0, e.y, 0));
                var z = m.MultiplyVector(new Vector3(0, 0, e.z));
                Vector3 Abs(Vector3 v) => new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
                return new Bounds(m.MultiplyPoint3x4(b.center), 2 * (Abs(x) + Abs(y) + Abs(z)));
            }
        }

        public void Initialize(Mesh rest, Material[] surfaces, ComputeShader shader = null)
        {
            DisposeResources();
            mesh = rest;
            materials = surfaces;
            compute = shader;
            blendWeights = new float[Model.morphs.Length];
            Invalidate();
        }

        // Index by PMX morph ID; the Inspector stores the additive manual contribution.
        public float GetBlendShapeWeight(int index) => blendWeights[index] + 100 * (pose?.morph[index] ?? 0);
        public void SetBlendShapeWeight(int index, float weight)
        {
            if (Model.morphs[index].type != 1)
                throw new ArgumentException("Expected a PMX vertex morph");
            blendWeights[index] = weight;
            dirty = true;
        }

        void OnEnable()
        {
            source = GetComponent<MmdAnimator>();
            source.PoseApplied += Apply;
            source.PoseRestored += Restore;
            Invalidate();
            source.Sync(Apply);
            RenderPipelineManager.beginCameraRendering += BeginCamera;
            Camera.onPreCull += BeforeCull;
        }

        void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= BeginCamera;
            Camera.onPreCull -= BeforeCull;
            if (source)
            {
                source.PoseApplied -= Apply;
                source.PoseRestored -= Restore;
            }
            Restore();
            DisposeResources();
            source = null;
        }

        void OnValidate() => Invalidate();
        void Invalidate()
        {
            dirty = true;
            resetHistory = true;
            cachedGroup = null;
        }
        void Apply(MmdPose frame)
        {
            pose = frame;
            dirty = true;
        }
        void Restore()
        {
            pose = null;
            Invalidate();
        }
        void DisposeResources()
        {
            cpu?.Dispose();
            cpu = null;
            gpu?.Dispose();
            gpu = null;
            data?.Release();
            data = null;
            output = null;
            renderedRevision = -1;
            previousFrame = lastDraw = -1;
        }

        bool Compatible(Mesh m)
        {
            if (!Model || !m.isReadable || m.vertexCount != Model.vertexCount ||
               m.bindposeCount != Model.bones.Length || m.subMeshCount != Model.materials.Length ||
               !m.HasVertexAttribute(VertexAttribute.Normal) || !m.HasVertexAttribute(VertexAttribute.BlendWeight))
                return false;
            for (int i = 0; i <= Model.extraUVCount; i++)
                if (!m.HasVertexAttribute(VertexAttribute.TexCoord0 + i))
                    return false;
            return true;
        }

        bool Prepare(bool useScale = false)
        {
            if (!mesh || !Model || bones == null || bones.Count != Model.bones.Length)
                return false;
            if (data == null || data.mesh != mesh || data.modes != Model.deform)
            {
                DisposeResources();
                if (!Compatible(mesh))
                    return false;
                data = MmdSkinData.Acquire(Model, mesh);
                palette = new MmdSkin.Rigid[data.bind.Length];
                morphs = new float[Model.morphs.Length];
                colors = new Color[Model.materials.Length];
                blocks = new MaterialPropertyBlock[colors.Length];
                Invalidate();
            }
            int limit = quality == SkinQuality.Auto ? (int)QualitySettings.skinWeights : (int)quality;
            limit = limit == 1 || limit == 2 ? limit : 4;
            bool changed = dirty || activeQuality != limit;
            activeQuality = limit;
            var inverse = transform.worldToLocalMatrix;
            if (useScale)
                inverse = Matrix4x4.Scale(transform.lossyScale) * inverse;
            var instances = bones;
            manualPose = false;
            for (int i = 0; i < palette.Length; i++)
            {
                var bone = instances[i];
                var m = bone ? inverse * bone.localToWorldMatrix * data.bind[i] : Matrix4x4.identity;
                if (!m.Equals(palette[i].matrix))
                {
                    palette[i] = new MmdSkin.Rigid(m);
                    changed = true;
                }
                if (!manualPose && (m.GetColumn(3) - new Vector4(0, 0, 0, 1)).sqrMagnitude > 1e-10f)
                    manualPose = true;
                if (!manualPose && (m.GetColumn(0) != new Vector4(1, 0, 0, 0) || m.GetColumn(1) != new Vector4(0, 1, 0, 0)
                    || m.GetColumn(2) != new Vector4(0, 0, 1, 0)))
                    manualPose = true;
            }
            if (!changed)
                return true;
            revision++;
            dirty = false;
            hasMorph = hasUV = false;
            var model = data.model;
            for (int i = 0; i < colors.Length; i++)
                colors[i] = model.materials[i].diffuse;
            for (int i = 0; i < morphs.Length; i++)
            {
                ref var m = ref model.morphs[i];
                float w = pose?.morph[i] ?? 0;
                if (m.type == 1 && i < blendWeights.Length)
                    w += blendWeights[i] * .01f;
                morphs[i] = w;
                if (w == 0)
                    continue;
                if (m.type == 1)
                    hasMorph = true;
                else if (m.type >= 3 && m.type <= 7)
                    hasUV = true;
                else if (m.type == 8)
                {
                    foreach (var o in m.offsets)
                        for (int j = 0; j < colors.Length; j++)
                            if (o.index == -1 || o.index == j)
                            {
                                Color d = o.diffuse;
                                colors[j] = o.operation == 0 ? colors[j] * Color.LerpUnclamped(Color.white, d, w) : colors[j] + d * w;
                            }
                }
            }
            for (int i = 0; i < colors.Length; i++)
            {
                if (colors[i] == (Color)model.materials[i].diffuse)
                {
                    blocks[i]?.Clear();
                    continue;
                }
                blocks[i] ??= new MaterialPropertyBlock();
                blocks[i].SetColor(BaseColor, colors[i]);
            }
            return true;
        }

        bool Rest => !manualPose && !hasMorph && !hasUV && pose == null;
        MmdDeformer Cpu => cpu ??= new MmdDeformer(data);
        // Compatibility accessor. Reading vertex arrays explicitly requests a CPU snapshot.
        public Mesh currentMesh
        {
            get
            {
                if (!isActiveAndEnabled || !Prepare() || Rest)
                    return mesh;
                return Cpu.Evaluate(null, palette, morphs, activeQuality, revision);
            }
        }
        public void BakeMesh(Mesh destination, bool useScale = false)
        {
            if (!destination || destination == mesh || destination == cpu?.Snapshot || destination == gpu?.result)
                throw new ArgumentException("Supply a separate destination mesh");
            try
            {
                if (!Prepare(useScale))
                    throw new InvalidOperationException("Missing or incompatible PMX mesh or rig");
                Cpu.Evaluate(destination, palette, morphs, activeQuality, revision, Rest);
            }
            finally { if (!isActiveAndEnabled) DisposeResources(); }
        }

        public GraphicsBuffer GetVertexBuffer() => output ? output.GetVertexBuffer(0) : null;
        public GraphicsBuffer GetUVBuffer() => gpu != null && output == gpu.result ? output.GetVertexBuffer(1) : null;
        public GraphicsBuffer GetVelocityBuffer() => gpu != null && output == gpu.result ? output.GetVertexBuffer(2) : null;

        void UpdateOutput()
        {
            int frame = Time.frameCount;
            bool next = previousFrame != frame;
            if (next)
            {
                previousMatrix = previousFrame == frame - 1 && !resetHistory ? lastMatrix : transform.localToWorldMatrix;
                lastMatrix = transform.localToWorldMatrix;
            }
            bool history = skinnedMotionVectors && !resetHistory && previousFrame == frame - 1 && gpu != null && output == gpu.result;
            if (Rest)
                output = mesh;
            else if (gpuSkinning)
            {
                if (renderedRevision != revision || output != gpu?.result || (next && clearVelocity))
                {
                    gpu ??= new MmdGpuSkin(data, compute);
                    clearVelocity = history && renderedRevision != revision;
                    gpu.Dispatch(palette, morphs, activeQuality, history, hasMorph, hasUV);
                    output = gpu.result;
                    skinningDispatches++;
                }
            }
            else if (renderedRevision != revision || output != cpu?.Snapshot)
            {
                output = Cpu.Evaluate(null, palette, morphs, activeQuality, revision);
                skinningDispatches++;
            }
            resetHistory = false;
            renderedRevision = revision;
            previousFrame = frame;
        }

        // Use the same size and thresholds without registering a hidden Renderer.
        bool Selected(Camera camera)
        {
            if (!lodGroup || !lodGroup.enabled)
                return true;
            if (cachedGroup != lodGroup)
            {
                lods = lodGroup.GetLODs();
                cachedGroup = lodGroup;
            }
            var t = lodGroup.transform;
            var scale = t.lossyScale;
            float size = lodGroup.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            float height = camera.orthographic ? camera.orthographicSize :
                Vector3.Distance(camera.transform.position, t.TransformPoint(lodGroup.localReferencePoint)) * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f);
            float ratio = QualitySettings.lodBias * size / (2 * Mathf.Max(height, .0001f));
            for (int i = QualitySettings.maximumLODLevel; i < lods.Length; i++)
                if (ratio >= lods[i].screenRelativeTransitionHeight)
                    return lodIndex == i;
            return false;
        }

        void BeginCamera(ScriptableRenderContext context, Camera camera) => Draw(camera);
        void BeforeCull(Camera camera)
        {
            if (!GraphicsSettings.currentRenderPipeline)
                Draw(camera);
        }

        void Draw(Camera camera)
        {
            if (!mesh || !camera || !gameObject.scene.IsValid())
                return;
            var scene = gameObject.scene;
            if (camera.scene.IsValid() && camera.scene != scene)
                return;
#if UNITY_EDITOR
            if(UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(scene) && camera.scene!=scene) return;
            if(camera.cameraType==CameraType.SceneView && UnityEditor.SceneVisibilityManager.instance.IsHidden(gameObject)) return;
#endif
            var world = bounds;
            bool visible = !forceRenderingOff && !(pose?.hidden >= .5f) && (camera.cullingMask & (1 << gameObject.layer)) != 0;
            if (visible)
            {
                GeometryUtility.CalculateFrustumPlanes(camera, planes);
                visible = GeometryUtility.TestPlanesAABB(planes, world) && Selected(camera);
            }
            if (!visible && !updateWhenOffscreen)
                return;
            if (!Prepare())
                return;
            UpdateOutput();
            if (!visible || materials.Length == 0)
                return;
            lastDraw = Time.frameCount;
            var rp = new RenderParams(null)
            {
                camera = camera,
                layer = gameObject.layer,
                entityId = gameObject.GetEntityId(),
                renderingLayerMask = renderingLayerMask,
                worldBounds = world,
                shadowCastingMode = shadowCastingMode,
                receiveShadows = receiveShadows,
                lightProbeUsage = lightProbeUsage,
                reflectionProbeUsage = reflectionProbeUsage,
                motionVectorMode = motionVectorGenerationMode,
                rendererPriority = rendererPriority,
                sortingLayerID = sortingLayerID,
                sortingOrder = sortingOrder
            };
#if UNITY_EDITOR
            rp.overrideSceneCullingMask=true;
            rp.sceneCullingMask=UnityEditor.SceneManagement.EditorSceneManager.GetSceneCullingMask(scene);
#endif
            var matrix = transform.localToWorldMatrix;
            for (int i = 0; i < materials.Length; i++)
            {
                if (!materials[i])
                    continue;
                rp.material = materials[i];
                var block = i < blocks.Length ? blocks[i] : null;
                rp.matProps = block != null && !block.isEmpty ? block : null;
                Graphics.RenderMesh(rp, output, Math.Min(i, output.subMeshCount - 1), matrix, previousMatrix);
            }
        }
    }
}
