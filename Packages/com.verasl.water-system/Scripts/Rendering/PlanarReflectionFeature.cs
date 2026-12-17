using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Unity.Scripting.LifecycleManagement;

namespace WaterSystem
{
    /// <summary>
    /// Renders planar reflections as a RenderGraph pass inside the main camera's frame, instead of
    /// spinning up a hidden reflection camera and a nested URP render.
    ///
    /// Flow per camera:
    ///  1. beginCameraRendering (we have a ScriptableRenderContext here): build mirrored view +
    ///     oblique projection, cull the scene from the mirrored viewpoint, stash the CullingResults.
    ///  2. RecordRenderGraph: draw opaques, skybox and transparents from those results into a
    ///     transient texture, then publish it as _PlanarReflectionTexture for the water shader.
    ///
    /// The plane and quality settings come from the active <see cref="PlanarReflections"/> component
    /// (which <see cref="Water"/> adds and configures). This feature is the only thing that renders
    /// planar reflections: a camera whose renderer doesn't have it gets none.
    ///
    /// Limitations: one reflection plane at a time (one global texture), no XR, no overlay cameras.
    /// Additional lights are only correct with the Forward rendering path. Forward+ and Deferred+ look lights
    /// up through clusters built from the main camera's view, which don't match the mirrored view, so
    /// reflected objects get wrong additional lighting there. The main light is fine in every mode.
    /// The first frame after URP creates a renderer has no reflection, because URP doesn't expose which
    /// renderer data a camera uses until that renderer enqueues this feature.
    /// </summary>
    // Statics follow the feature's Create/Register and Dispose (renderer lifetime), not Play mode. s_Subscribed
    // mirrors the RenderPipelineManager subscriptions, so resetting it automatically would re-subscribe twice.
    [NoAutoStaticsCleanup]
    public class PlanarReflectionFeature : ScriptableRendererFeature
    {
        // ---- static plumbing shared between instances (one per renderer data that has the feature) ----

        static readonly List<PlanarReflectionFeature> s_Instances = new();
        static bool s_Subscribed;

        // Per-camera culling for the current context render only; cleared at the start of each one, so it
        // never outlives the frame its CullingResults belong to.
        static readonly Dictionary<Camera, ReflectionView> s_Views = new();

        internal struct ReflectionView
        {
            public CullingResults cullResults;
            public Matrix4x4 view;           // mirrored world->view
            public Matrix4x4 projection;     // oblique, near plane on the water
            public Matrix4x4 skyProjection;  // non-oblique, so the sky isn't clipped by the near plane
            public Vector3 position;         // mirrored camera position
            public LayerMask layers;
            public float resolutionScale;
            public bool shadows;
        }

        // Renderers (not cameras) that have enqueued this feature. There are only a handful, they are all
        // dropped when URP disposes them (which disposes us), and destroyed cameras can't pile up here.
        readonly HashSet<ScriptableRenderer> m_Renderers = new();
        PlanarReflectionPass m_Pass;

        /// <summary>True when an active feature instance renders reflections for this camera.</summary>
        public static bool HandlesCamera(Camera camera)
        {
            if (s_Instances.Count == 0 || !IsEligible(camera)) return false;
            var renderer = RendererFor(camera);
            if (renderer == null) return false;
            foreach (var f in s_Instances)
                if (f != null && f.isActive && f.m_Renderers.Contains(renderer))
                    return true;
            return false;
        }

        // Same rule URP uses to pick the renderer for a camera (UniversalRenderPipeline.GetRenderer).
        static ScriptableRenderer RendererFor(Camera camera)
        {
            var asset = UniversalRenderPipeline.asset;
            if (asset == null) return null;
            ScriptableRenderer renderer = null;
            if (camera.cameraType != CameraType.SceneView && camera.TryGetComponent(out UniversalAdditionalCameraData data))
                renderer = data.scriptableRenderer;
            return renderer ?? asset.scriptableRenderer;
        }

        static bool IsEligible(Camera camera)
        {
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return false;
            if (camera.stereoEnabled) return false; // single mirrored view only; no XR support
            if (camera.TryGetComponent(out UniversalAdditionalCameraData data) && data.renderType == CameraRenderType.Overlay)
                return false; // would re-render and overwrite the base camera's reflection

            // Only cameras that can see the water need a reflection. This also skips utility cameras like
            // Water's top-down depth capture.
            var source = PlanarReflections.Active;
            return source != null && (camera.cullingMask & (1 << source.gameObject.layer)) != 0;
        }

        void Register()
        {
            if (!s_Instances.Contains(this))
                s_Instances.Add(this);
            if (s_Subscribed) return;
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            s_Subscribed = true;
        }

        public override void Create()
        {
            m_Pass ??= new PlanarReflectionPass();
            Register();
        }

        protected override void Dispose(bool disposing)
        {
            m_Renderers.Clear();
            s_Instances.Remove(this);
            if (s_Instances.Count > 0 || !s_Subscribed) return;
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            s_Subscribed = false;
            s_Views.Clear();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            // Self-heal: if one renderer disposed this instance while another still uses it (the same
            // renderer data shared by several pipeline assets), being enqueued puts it back.
            Register();

            ref var cameraData = ref renderingData.cameraData;
            if (cameraData.renderType == CameraRenderType.Overlay || cameraData.xrRendering) return;
            var camera = cameraData.camera;
            if (!IsEligible(camera)) return;

            // Remember the renderer even if we have nothing to draw yet, so culling runs for its cameras.
            m_Renderers.Add(renderer);

            if (!s_Views.TryGetValue(camera, out var view)) return;

            // Always after URP's shadow pass, so shader keywords (shadows, soft shadows, shadowmask...) are
            // in the same state the main opaque pass will see. Before it, URP has just turned those
            // keywords off, and builds strip the "shadows off" variants (UniversalRendererData
            // stripShadowsOffVariants), so some materials fail to draw in players only.
            m_Pass.renderPassEvent = RenderPassEvent.AfterRenderingShadows;
            renderer.EnqueuePass(m_Pass);
        }

        // ---- culling (needs a ScriptableRenderContext, which RecordRenderGraph doesn't get) ----

        static void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            s_Views.Clear();

            // Re-subscribe so our beginCameraRendering handler runs after everything else's. Things like
            // CloudRenderer issue Graphics.DrawMesh for the camera in that callback, and they must be
            // queued before we cull or they'd be missing from the reflection.
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            var source = PlanarReflections.Active;
            if (source == null || !HandlesCamera(camera)) return;
            if (!camera.TryGetCullingParameters(false, out var cullParams)) return;

            source.GetPlane(out var planePos, out var planeNormal);
            var settings = source.m_settings;

            // Mirror the camera about the water plane.
            var plane = new Vector4(planeNormal.x, planeNormal.y, planeNormal.z, -Vector3.Dot(planeNormal, planePos));
            var reflect = ReflectionMatrix(plane);
            var view = camera.worldToCameraMatrix * reflect;
            var cameraPos = camera.transform.position;
            var position = reflect.MultiplyPoint(cameraPos);

            // Keep the side of the plane the real camera is on: above water that's the scene above the
            // surface, from below it's the scene underneath.
            var keepNormal = Vector3.Dot(planeNormal, cameraPos - planePos) >= 0f ? planeNormal : -planeNormal;

            // Oblique near plane at the water (nudged by the clip offset), so nothing on the far side is drawn.
            var proj = camera.projectionMatrix;
            var clipPoint = planePos + keepNormal * settings.m_ClipPlaneOffset;
            var viewPlanePos = view.MultiplyPoint(clipPoint);
            var viewPlaneNormal = view.MultiplyVector(keepNormal).normalized;
            var viewPlane = new Vector4(viewPlaneNormal.x, viewPlaneNormal.y, viewPlaneNormal.z,
                -Vector3.Dot(viewPlanePos, viewPlaneNormal));
            var oblique = ObliqueProjection(proj, viewPlane);

            // Frustum side/far planes from the regular projection (an oblique far plane is skewed and
            // over-culls); near plane is the water itself, facing the kept side.
            var planes = GeometryUtility.CalculateFrustumPlanes(proj * view);
            planes[4] = new Plane(keepNormal, clipPoint);
            for (var i = 0; i < 6; i++)
                cullParams.SetCullingPlane(i, planes[i]);
            cullParams.cullingPlaneCount = 6;
            cullParams.cullingMatrix = proj * view;
            cullParams.origin = position;
            cullParams.cullingMask = (uint)settings.m_ReflectLayers.value;
            cullParams.shadowDistance = 0f;
            // No occlusion culling (the data is baked for the real viewpoint) and no shadow casters: we
            // reuse the main camera's shadow map. Lighting stays on so per-object light data is filled
            // in (URP's GetMainLight() reads unity_LightData.z); indices are remapped onto URP's light
            // buffers at record time.
            cullParams.cullingOptions &= ~(CullingOptions.OcclusionCull | CullingOptions.ShadowCasters);
            cullParams.cullingOptions |= CullingOptions.NeedsLighting;

            var lod = cullParams.lodParameters;
            lod.cameraPosition = position;
            cullParams.lodParameters = lod;

            s_Views[camera] = new ReflectionView
            {
                cullResults = context.Cull(ref cullParams),
                view = view,
                projection = oblique,
                skyProjection = proj,
                position = position,
                layers = settings.m_ReflectLayers,
                resolutionScale = PlanarReflections.GetScaleValue(settings.m_ResolutionMultiplier),
                shadows = settings.m_Shadows,
            };
        }

        // Reflection of points across plane (n, d), n normalized.
        static Matrix4x4 ReflectionMatrix(Vector4 p)
        {
            var m = Matrix4x4.identity;
            m.m00 = 1f - 2f * p.x * p.x; m.m01 = -2f * p.x * p.y;      m.m02 = -2f * p.x * p.z;      m.m03 = -2f * p.w * p.x;
            m.m10 = -2f * p.y * p.x;     m.m11 = 1f - 2f * p.y * p.y;  m.m12 = -2f * p.y * p.z;      m.m13 = -2f * p.w * p.y;
            m.m20 = -2f * p.z * p.x;     m.m21 = -2f * p.z * p.y;      m.m22 = 1f - 2f * p.z * p.z;  m.m23 = -2f * p.w * p.z;
            return m;
        }

        // Lengyel's oblique near-plane projection (same maths as Camera.CalculateObliqueMatrix, but
        // usable with any projection matrix). clipPlane is in view space.
        static Matrix4x4 ObliqueProjection(Matrix4x4 proj, Vector4 clipPlane)
        {
            var q = proj.inverse * new Vector4(Mathf.Sign(clipPlane.x), Mathf.Sign(clipPlane.y), 1f, 1f);
            var c = clipPlane * (2f / Vector4.Dot(clipPlane, q));
            proj.m20 = c.x - proj.m30;
            proj.m21 = c.y - proj.m31;
            proj.m22 = c.z - proj.m32;
            proj.m23 = c.w - proj.m33;
            return proj;
        }

        // ---- the render pass ----

        class PlanarReflectionPass : ScriptableRenderPass
        {
            const string k_Name = "Planar Reflections";
            static readonly int s_ReflectionTexId = Shader.PropertyToID("_PlanarReflectionTexture");
            static readonly int s_WorldSpaceCameraPosId = Shader.PropertyToID("_WorldSpaceCameraPos");
            static readonly int s_FogParamsId = Shader.PropertyToID("unity_FogParams");
            static readonly int s_MainLightShadowmapId = Shader.PropertyToID("_MainLightShadowmapTexture");

            static readonly ShaderTagId[] s_ShaderTags =
            {
                new("UniversalForward"),
                new("UniversalForwardOnly"),
                new("SRPDefaultUnlit"),
            };

            readonly ProfilingSampler m_Sampler = new(k_Name);

            class PassData
            {
                public RendererListHandle opaques;
                public RendererListHandle skybox;
                public RendererListHandle transparents;
                public Matrix4x4 reflView, reflProj;
                public Vector3 reflPos;
                public Matrix4x4 camView, camProj;
                public Vector3 camPos;
                public Vector4 fogParams;
                // Reflection shadows off: shadow map swapped for an empty one during our draws.
                public bool swapShadowmap;
                public TextureHandle emptyShadowmap;
                public TextureHandle mainShadowmap;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var cameraData = frameData.Get<UniversalCameraData>();
                if (!s_Views.TryGetValue(cameraData.camera, out var rv)) return;

                // Size from the camera target (already includes render scale) times the quality multiplier.
                var targetDesc = cameraData.cameraTargetDescriptor;
                var width = Mathf.Max(1, (int)(targetDesc.width * rv.resolutionScale));
                var height = Mathf.Max(1, (int)(targetDesc.height * rv.resolutionScale));

                var colorFormat = SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.Render)
                    ? GraphicsFormat.B10G11R11_UFloatPack32
                    : GraphicsFormat.R16G16B16A16_SFloat;

                var color = renderGraph.CreateTexture(new TextureDesc(width, height)
                {
                    name = "_PlanarReflectionTexture",
                    format = colorFormat,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = true,
                    clearColor = Color.clear,
                });
                var depth = renderGraph.CreateTexture(new TextureDesc(width, height)
                {
                    name = "_PlanarReflectionDepth",
                    format = SystemInfo.GetGraphicsFormat(DefaultFormat.DepthStencil),
                    clearBuffer = true,
                });

                using var builder = renderGraph.AddRasterRenderPass<PassData>(k_Name, out var data, m_Sampler);

                var opaqueSort = new SortingSettings(cameraData.camera)
                {
                    criteria = SortingCriteria.CommonOpaque,
                    worldToCameraMatrix = rv.view,
                    cameraPosition = rv.position,
                };
                var transparentSort = opaqueSort;
                transparentSort.criteria = SortingCriteria.CommonTransparent;

                // Same per-object data URP uses for this camera (lights, lightmaps, probes, shadowmask...).
                var renderingData = frameData.Get<UniversalRenderingData>();
                var lightData = frameData.Get<UniversalLightData>();
                var perObject = renderingData.perObjectData;
                RemapLightIndices(rv.cullResults, renderingData, lightData);

                data.opaques = CreateList(renderGraph, rv, opaqueSort, RenderQueueRange.opaque, perObject);
                data.transparents = CreateList(renderGraph, rv, transparentSort, RenderQueueRange.transparent, perObject);
                data.skybox = renderGraph.CreateSkyboxRendererList(cameraData.camera, rv.skyProjection, rv.view);

                data.reflView = rv.view;
                data.reflProj = rv.projection;
                data.reflPos = rv.position;
                data.camView = cameraData.GetViewMatrix();
                data.camProj = cameraData.GetProjectionMatrix();
                data.camPos = cameraData.worldSpaceCameraPos;
                data.fogParams = CurrentFogParams();

                // Reflection shadows off: point the main light shadow map at Render Graph's default shadow
                // texture (cleared to the far plane, so every test reads as lit) for our draws, then back to
                // this frame's real one. Unlike changing _MainLightShadowParams, both values are known here,
                // so nothing has to be read back, and shader keywords stay as URP set them.
                var resourceData = frameData.Get<UniversalResourceData>();
                data.swapShadowmap = !rv.shadows && resourceData.mainShadowsTexture.IsValid();
                if (data.swapShadowmap)
                {
                    data.emptyShadowmap = renderGraph.defaultResources.defaultShadowTexture;
                    data.mainShadowmap = resourceData.mainShadowsTexture;
                    builder.UseTexture(data.emptyShadowmap);
                    builder.UseTexture(data.mainShadowmap);
                }

                builder.UseRendererList(data.opaques);
                builder.UseRendererList(data.skybox);
                builder.UseRendererList(data.transparents);
                builder.SetRenderAttachment(color, 0);
                builder.SetRenderAttachmentDepth(depth);
                // Declare reads of whatever global textures are bound so far this frame (the shadow map when
                // reflection shadows are on, since we then run after it), in case reflected materials sample them.
                builder.UseAllGlobalTextures(true);
                builder.AllowGlobalStateModification(true);  // matrices, camera pos, fog, shadow strength
                builder.AllowPassCulling(false);             // output is only consumed via a global
                builder.SetGlobalTextureAfterPass(color, s_ReflectionTexId);

                builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                {
                    var cmd = ctx.cmd;

                    // Mirrored view flips winding.
                    cmd.SetInvertCulling(true);
                    cmd.SetViewProjectionMatrices(d.reflView, d.reflProj);
                    cmd.SetGlobalVector(s_WorldSpaceCameraPosId, d.reflPos);
                    // Fog uses clip-space depth, which the oblique projection distorts: neutralise it
                    // (factor = 1 for linear, exp and exp2) instead of touching RenderSettings.
                    cmd.SetGlobalVector(s_FogParamsId, new Vector4(0f, 0f, 0f, 1f));
                    // The "Shadows" setting: off means reflected objects sample an empty shadowmap.
                    if (d.swapShadowmap)
                        cmd.SetGlobalTexture(s_MainLightShadowmapId, d.emptyShadowmap);

                    cmd.DrawRendererList(d.opaques);
                    cmd.DrawRendererList(d.skybox);
                    cmd.DrawRendererList(d.transparents);

                    // Restore what later passes expect. Everything here is per-camera data known at record
                    // time (same as URP's SetCameraMatrices, no inverses), not values read back from globals.
                    cmd.SetInvertCulling(false);
                    cmd.SetViewProjectionMatrices(d.camView, d.camProj);
                    cmd.SetGlobalVector(s_WorldSpaceCameraPosId, d.camPos);
                    cmd.SetGlobalVector(s_FogParamsId, d.fogParams);
                    if (d.swapShadowmap)
                        cmd.SetGlobalTexture(s_MainLightShadowmapId, d.mainShadowmap);
                });
            }

            static RendererListHandle CreateList(RenderGraph rg, in ReflectionView rv, SortingSettings sort, RenderQueueRange range, PerObjectData perObject)
            {
                var drawing = new DrawingSettings(s_ShaderTags[0], sort)
                {
                    perObjectData = perObject,
                    enableInstancing = true,
                };
                for (var i = 1; i < s_ShaderTags.Length; i++)
                    drawing.SetShaderPassName(i, s_ShaderTags[i]);

                var filtering = new FilteringSettings(range, rv.layers);
                var cull = rv.cullResults;
                return rg.CreateRendererList(new RendererListParams(cull, drawing, filtering));
            }

            // Our cull has its own visible-light list, but the shaders index into the additional-light
            // buffer URP built from the main cull. Map each of our lights onto URP's buffer slot for the
            // same Light, or -1 to drop it.
            //
            // URP applies its own index map while *executing* its light setup pass, which is after we
            // record, so we can't read it back. Instead this reproduces ForwardLights.SetupPerObjectLightIndices:
            // the main light is dropped (handled globally), later lights shift down by one, unsupported
            // types and anything past the additional-light limit are dropped.
            static void RemapLightIndices(CullingResults ours, UniversalRenderingData renderingData, UniversalLightData lightData)
            {
                var ourLights = ours.visibleLights;
                var map = new NativeArray<int>(ourLights.Length, Allocator.Temp);
                for (var i = 0; i < map.Length; i++)
                    map[i] = -1;

                // Forward+/Deferred+ use a clustered light loop and ignore per-object indices; with no
                // additional lights URP doesn't build a buffer at all.
                var clustered = renderingData.renderingMode == RenderingMode.ForwardPlus ||
                                renderingData.renderingMode == RenderingMode.DeferredPlus;
                if (!clustered && lightData.additionalLightsCount > 0)
                {
                    var urpLights = lightData.visibleLights;
                    var urpSlots = new NativeArray<int>(urpLights.Length, Allocator.Temp);
                    for (var j = 0; j < urpSlots.Length; j++)
                        urpSlots[j] = -1;

                    var maxAdditional = UniversalRenderPipeline.maxVisibleAdditionalLights;
                    int globalCount = 0, additionalCount = 0;
                    for (var j = 0; j < urpLights.Length && additionalCount < maxAdditional; j++)
                    {
                        if (j == lightData.mainLightIndex)
                        {
                            globalCount++;
                            continue;
                        }
                        var type = urpLights[j].lightType;
                        if (type == LightType.Directional || type == LightType.Spot || type == LightType.Point)
                            urpSlots[j] = j - globalCount;
                        additionalCount++;
                    }

                    for (var i = 0; i < ourLights.Length; i++)
                    {
                        var light = ourLights[i].light;
                        for (var j = 0; j < urpLights.Length; j++)
                        {
                            if (urpLights[j].light != light) continue;
                            map[i] = urpSlots[j];
                            break;
                        }
                    }
                    urpSlots.Dispose();
                }

                ours.SetLightIndexMap(map);
                map.Dispose();
            }

            // Mirrors how the engine packs unity_FogParams from RenderSettings.
            static Vector4 CurrentFogParams()
            {
                var density = RenderSettings.fogDensity;
                var start = RenderSettings.fogStartDistance;
                var end = RenderSettings.fogEndDistance;
                var invRange = Mathf.Abs(end - start) > 0.0001f ? 1f / (end - start) : 0f;
                return new Vector4(density / Mathf.Sqrt(Mathf.Log(2f)), density / Mathf.Log(2f), -invRange, end * invRange);
            }
        }
    }
}
