using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Unity.Scripting.LifecycleManagement;

//[DisallowMultipleRendererFeature] // once not internal, this needs to be here
public class GlobalVolumeFeature : ScriptableRendererFeature
{
    // volumeHolder is a HideAndDontSave GameObject that outlives play sessions. Keep the reference so it is reused.
    // If the reference is lost anyway (e.g. a script reload resets statics), Setup adopts the existing holder
    // instead of creating a second one.
    [NoAutoStaticsCleanup]
    class GlobalVolumePass : ScriptableRenderPass
    {
        public VolumeProfile _baseProfile;
        public List<VolumeProfile> _qualityProfiles;
        public LayerMask _layerMask;

        private Volume vol;
        private Volume qualityVol;
        public static GameObject volumeHolder;
        private const string HolderName = "[DefaultVolume]";
        
        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            Setup();
        }

        public void Setup()
        {
            if (volumeHolder == null)
                volumeHolder = FindExistingHolder();

            if (volumeHolder == null)
            {
                volumeHolder = new GameObject(HolderName);
                vol = volumeHolder.AddComponent<Volume>();
                vol.isGlobal = true;
                qualityVol = volumeHolder.AddComponent<Volume>();
                qualityVol.isGlobal = true;
                volumeHolder.hideFlags = HideFlags.HideAndDontSave;
            }
            else if (!vol || !qualityVol || vol.gameObject != volumeHolder)
            {
                // A pass recreated by Create(), or an adopted holder: pick up its Volumes.
                var vols = volumeHolder.GetComponents<Volume>();
                if (vols.Length >= 2)
                {
                    vol = vols[0];
                    qualityVol = vols[1];
                }
            }

            if (vol && _baseProfile)
            {
                vol.sharedProfile = _baseProfile;
            }

            if(qualityVol && _qualityProfiles != null)
            {
                var index = QualitySettings.GetQualityLevel();

                if(_qualityProfiles.Count > index && _qualityProfiles[index] != null)
                    qualityVol.sharedProfile = _qualityProfiles?[index];
            }
        }

        // GameObject.Find can't see HideAndDontSave objects, so search all objects. Keeps the first holder found
        // and destroys any extras, so at most one set of default volumes is ever active.
        private static GameObject FindExistingHolder()
        {
            GameObject found = null;
            foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (go.name != HolderName || go.hideFlags != HideFlags.HideAndDontSave)
                    continue;
                if (found == null)
                {
                    found = go;
                    continue;
                }
                if (Application.isPlaying)
                    Destroy(go);
                else
                    DestroyImmediate(go);
            }
            return found;
        }
    }

    GlobalVolumePass m_ScriptablePass;

    public LayerMask _layerMask;
    public VolumeProfile _baseProfile;
    public List<VolumeProfile> _qualityProfiles = new List<VolumeProfile>();

    /// <inheritdoc/>
    public override void Create()
    {
        m_ScriptablePass = new GlobalVolumePass
        {
            // Configures where the render pass should be injected.
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents,
            _baseProfile = this._baseProfile,
            _layerMask = this._layerMask,
            _qualityProfiles = this._qualityProfiles,
        };
    }

    // Here you can inject one or multiple render passes in the renderer.
    // This method is called when setting up the renderer once per-camera.
    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        renderer.EnqueuePass(m_ScriptablePass);
    }
}


