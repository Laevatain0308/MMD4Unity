using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using MMD.Runtime.Assets;
using MMD.Runtime.Rendering;

namespace MMD.Runtime.Animation
{
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(MmdCharacterAnimator)), Icon("UnityEngine/SkinnedMeshRenderer Icon")]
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
        MmdCharacterAnimator source;
        MmdCharacterPose pose;
        struct MaterialMorphState
        {
            public Vector4 mulDiffuse, addDiffuse;
            public Vector3 mulSpecular, addSpecular;
            public float mulPower, addPower;
            public Vector3 mulAmbient, addAmbient;
            public Vector4 mulEdge, addEdge;
            public float mulEdgeSize, addEdgeSize;
            public Vector4 mulTex, addTex;
            public Vector4 mulSphere, addSphere;
            public Vector4 mulToon, addToon;
            public bool touched;

            public void Reset()
            {
                mulDiffuse = mulEdge = mulTex = mulSphere = mulToon = Vector4.one;
                mulSpecular = mulAmbient = Vector3.one;
                mulPower = mulEdgeSize = 1f;
                addDiffuse = addEdge = addTex = addSphere = addToon = Vector4.zero;
                addSpecular = addAmbient = Vector3.zero;
                addPower = addEdgeSize = 0f;
                touched = false;
            }
        }

        MmdSkin.Rigid[] palette;
        MmdSkeleton paletteRig;
        ulong paletteRevision;
        Matrix4x4 paletteBasis;
        Matrix4x4[] boneMatrices;
        bool paletteValid;
        float[] morphs;
        int[] matMorphIndices;
        float[] lastMatWeights;
        bool[] hiddenMaterials;
        MaterialMorphState[] matMorphs;
        MaterialPropertyBlock[] blocks;
        readonly Plane[] planes = new Plane[6];
        LODGroup cachedGroup;
        LOD[] lods;
        bool dirty, matMorphDirty = true, manualPose, hasMorph, hasUV, clearVelocity, resetHistory = true;
        int revision, activeQuality, renderedRevision = -1, previousFrame = -1, lastDraw = -1;
        Matrix4x4 lastMatrix, previousMatrix;
        Mesh output;

        static Vector4 Mul4(Vector4 a, Vector4 b) => new(a.x * b.x, a.y * b.y, a.z * b.z, a.w * b.w);
        static Vector3 Mul3(Vector3 a, Vector3 b) => new(a.x * b.x, a.y * b.y, a.z * b.z);

        public MmdCharacterAnimator animator => source ? source : GetComponent<MmdCharacterAnimator>();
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
                paletteValid = false;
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
            source = GetComponent<MmdCharacterAnimator>();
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
            matMorphDirty = true;
            resetHistory = true;
            cachedGroup = null;
        }
        void Apply(MmdCharacterPose frame)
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
            paletteRig = null;
            boneMatrices = null;
            paletteValid = false;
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

        Transform[] BoneArray => overrides.Length > 0 ? overrides : animator.BoneArray;

        // Do not consume Transform.hasChanged, which is shared with other components.
        // Matrix comparison also catches ancestor, scale and same-frame edits.
        bool MatricesMatch(Transform[] instances)
        {
            if (boneMatrices == null) return false;
            for (int i = 0; i < boneMatrices.Length; i++)
            {
                var bone = instances[i];
                if (!bone || !bone.localToWorldMatrix.Equals(boneMatrices[i])) return false;
            }
            return true;
        }

        bool Prepare(bool useScale = false)
        {
            var instances = BoneArray;
            if (!mesh || !Model || instances == null || instances.Length != Model.bones.Length)
                return false;
            if (data == null || data.mesh != mesh || data.modes != Model.deform)
            {
                DisposeResources();
                if (!Compatible(mesh))
                    return false;
                data = MmdSkinData.Acquire(Model, mesh);
                palette = new MmdSkin.Rigid[data.bind.Length];
                morphs = new float[Model.morphs.Length];
                var matIndices = new List<int>();
                for (int i = 0; i < Model.morphs.Length; i++)
                    if (Model.morphs[i].type == 8)
                        matIndices.Add(i);
                matMorphIndices = matIndices.ToArray();
                lastMatWeights = new float[matMorphIndices.Length];
                matMorphs = new MaterialMorphState[Model.materials.Length];
                hiddenMaterials = new bool[Model.materials.Length];
                blocks = new MaterialPropertyBlock[matMorphs.Length];
                Invalidate();
            }
            int limit = quality == SkinQuality.Auto ? (int)QualitySettings.skinWeights : (int)quality;
            limit = limit == 1 || limit == 2 ? limit : 4;
            bool changed = dirty || activeQuality != limit;
            activeQuality = limit;
            var inverse = transform.worldToLocalMatrix;
            if (useScale)
                inverse = Matrix4x4.Scale(transform.lossyScale) * inverse;
            var preview = overrides.Length == 0 ? animator.PreviewRig : null;
            var previewScale = useScale ? Matrix4x4.Scale(transform.lossyScale) : Matrix4x4.identity;
            var basis = preview == null ? inverse : previewScale;
            bool paletteCurrent = paletteValid && preview == paletteRig && basis.Equals(paletteBasis) &&
                (preview != null ? preview.Revision == paletteRevision : MatricesMatch(instances));
            if (!changed && paletteCurrent)
                return true;
            if (!paletteCurrent)
            {
                paletteRig = preview;
                paletteRevision = preview?.Revision ?? 0;
                paletteBasis = basis;
                paletteValid = true;
                if (preview == null) boneMatrices ??= new Matrix4x4[palette.Length];
                manualPose = false;
                for (int i = 0; i < palette.Length; i++)
                {
                    Matrix4x4 m;
                    if (preview != null)
                    {
                        var p = preview.World(i);
                        m = previewScale * Matrix4x4.TRS(p.position, p.rotation, Vector3.one) * data.bind[i];
                    }
                    else
                    {
                        var bone = instances[i];
                        if (bone)
                        {
                            boneMatrices[i] = bone.localToWorldMatrix;
                            m = inverse * boneMatrices[i] * data.bind[i];
                        }
                        else
                        {
                            boneMatrices[i] = default;
                            m = Matrix4x4.identity;
                        }
                    }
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
            }
            if (!changed)
                return true;
            revision++;
            dirty = false;
            hasMorph = hasUV = false;
            var model = data.model;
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
            }
            bool matChanged = matMorphDirty;
            for (int k = 0; k < matMorphIndices.Length; k++)
            {
                float w = morphs[matMorphIndices[k]];
                if (w != lastMatWeights[k])
                {
                    lastMatWeights[k] = w;
                    matChanged = true;
                }
            }
            if (matChanged)
            {
                matMorphDirty = false;
                for (int i = 0; i < matMorphs.Length; i++)
                    matMorphs[i].Reset();
                for (int k = 0; k < matMorphIndices.Length; k++)
                {
                    float w = lastMatWeights[k];
                    if (w == 0f)
                        continue;
                    ref var m = ref model.morphs[matMorphIndices[k]];
                    foreach (var o in m.offsets)
                    {
                        int first = o.index == -1 ? 0 : o.index;
                        int last = o.index == -1 ? matMorphs.Length - 1 : o.index;
                        if (first < 0 || last >= matMorphs.Length)
                            continue;
                        for (int j = first; j <= last; j++)
                        {
                            ref var st = ref matMorphs[j];
                            st.touched = true;
                            if (o.operation == 0)
                            {
                                st.mulDiffuse = Mul4(st.mulDiffuse, Vector4.LerpUnclamped(Vector4.one, o.diffuse, w));
                                st.mulSpecular = Mul3(st.mulSpecular, Vector3.LerpUnclamped(Vector3.one, o.specular, w));
                                st.mulPower *= Mathf.LerpUnclamped(1f, o.power, w);
                                st.mulAmbient = Mul3(st.mulAmbient, Vector3.LerpUnclamped(Vector3.one, o.ambient, w));
                                st.mulEdge = Mul4(st.mulEdge, Vector4.LerpUnclamped(Vector4.one, o.edge, w));
                                st.mulEdgeSize *= Mathf.LerpUnclamped(1f, o.edgeSize, w);
                                st.mulTex = Mul4(st.mulTex, Vector4.LerpUnclamped(Vector4.one, o.textureTint, w));
                                st.mulSphere = Mul4(st.mulSphere, Vector4.LerpUnclamped(Vector4.one, o.sphereTint, w));
                                st.mulToon = Mul4(st.mulToon, Vector4.LerpUnclamped(Vector4.one, o.toonTint, w));
                            }
                            else
                            {
                                st.addDiffuse += o.diffuse * w;
                                st.addSpecular += o.specular * w;
                                st.addPower += o.power * w;
                                st.addAmbient += o.ambient * w;
                                st.addEdge += o.edge * w;
                                st.addEdgeSize += o.edgeSize * w;
                                st.addTex += o.textureTint * w;
                                st.addSphere += o.sphereTint * w;
                                st.addToon += o.toonTint * w;
                            }
                        }
                    }
                }
                for (int i = 0; i < matMorphs.Length; i++)
                {
                    ref var st = ref matMorphs[i];
                    ref var s = ref model.materials[i];
                    if (!st.touched)
                    {
                        blocks[i]?.Clear();
                        hiddenMaterials[i] = s.diffuse.w <= 0.001f;
                        continue;
                    }
                    var diffuse = Mul4(s.diffuse, st.mulDiffuse) + st.addDiffuse;
                    diffuse.w = Mathf.Clamp01(diffuse.w);
                    hiddenMaterials[i] = diffuse.w <= 0.001f;
                    var block = blocks[i] ??= new MaterialPropertyBlock();
                    var specular = Mul3(s.specular, st.mulSpecular) + st.addSpecular;
                    float power = Mathf.Max(0f, s.power * st.mulPower + st.addPower);
                    var ambient = Mul3(s.ambient, st.mulAmbient) + st.addAmbient;
                    var edge = Mul4(s.edge, st.mulEdge) + st.addEdge;
                    edge.w = Mathf.Clamp01(edge.w);
                    float edgeSize = Mathf.Max(0f, s.edgeSize * st.mulEdgeSize + st.addEdgeSize);
                    block.SetColor(MmdShaderProperties.BaseColorId, MmdShaderProperties.ToShaderColor(diffuse));
                    block.SetColor(MmdShaderProperties.AmbientColorId, MmdShaderProperties.ToShaderColor(ambient));
                    block.SetColor(MmdShaderProperties.SpecularColorId, MmdShaderProperties.ToShaderColor(specular));
                    block.SetFloat(MmdShaderProperties.SpecularPowerId, power);
                    block.SetColor(MmdShaderProperties.EdgeColorId, MmdShaderProperties.ToShaderColor(edge));
                    block.SetFloat(MmdShaderProperties.EdgeWidthId, edgeSize);
                    block.SetVector(MmdShaderProperties.TextureMulId, st.mulTex);
                    block.SetVector(MmdShaderProperties.TextureAddId, st.addTex);
                    block.SetVector(MmdShaderProperties.SphereMulId, st.mulSphere);
                    block.SetVector(MmdShaderProperties.SphereAddId, st.addSphere);
                    block.SetVector(MmdShaderProperties.ToonMulId, st.mulToon);
                    block.SetVector(MmdShaderProperties.ToonAddId, st.addToon);
                }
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
                if (!materials[i] || (hiddenMaterials != null && i < hiddenMaterials.Length && hiddenMaterials[i]))
                    continue;
                rp.material = materials[i];
                var block = i < blocks.Length ? blocks[i] : null;
                rp.matProps = block != null && !block.isEmpty ? block : null;
                Graphics.RenderMesh(rp, output, Math.Min(i, output.subMeshCount - 1), matrix, previousMatrix);
            }
        }
    }
}
