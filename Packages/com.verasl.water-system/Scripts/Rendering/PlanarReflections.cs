using System;
using System.Collections.Generic;
using UnityEngine.Serialization;
using Unity.Scripting.LifecycleManagement;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Describes a planar reflection: the plane (from <see cref="target"/>) and its quality settings.
    /// The reflection itself is rendered by WaterSystem.PlanarReflectionFeature, which must be on the
    /// renderer of every camera that should show reflections; cameras without it get none.
    /// </summary>
    // s_Enabled is kept in step by OnEnable/OnDisable. [ExecuteAlways] instances stay enabled across Play mode
    // transitions, so an automatic reset could drop live registrations.
    [NoAutoStaticsCleanup]
    [ExecuteAlways]
    public class PlanarReflections : MonoBehaviour
    {
        [Serializable]
        public enum ResolutionMulltiplier
        {
            Full,
            Half,
            Third,
            Quarter
        }

        [Serializable]
        public class PlanarReflectionSettings
        {
            public ResolutionMulltiplier m_ResolutionMultiplier = ResolutionMulltiplier.Third;
            public float m_ClipPlaneOffset = 0.07f;
            public LayerMask m_ReflectLayers = -1;
            public bool m_Shadows;
        }

        [SerializeField]
        public PlanarReflectionSettings m_settings = new PlanarReflectionSettings();

        public GameObject target;
        [FormerlySerializedAs("camOffset")] public float m_planeOffset;

        // Enabled instances in enable order. Active is the most recently enabled one that is still
        // enabled, so disabling one water surface falls back to another instead of losing reflections.
        private static readonly List<PlanarReflections> s_Enabled = new();

        /// <summary>The most recently enabled instance; WaterSystem.PlanarReflectionFeature reads its plane and settings.</summary>
        public static PlanarReflections Active => s_Enabled.Count > 0 ? s_Enabled[s_Enabled.Count - 1] : null;

        /// <summary>World-space point on, and normal of, the reflection plane.</summary>
        public void GetPlane(out Vector3 position, out Vector3 normal)
        {
            position = Vector3.zero;
            normal = Vector3.up;
            if (target != null)
            {
                position = target.transform.position + Vector3.up * m_planeOffset;
                normal = target.transform.up;
            }
        }

        public static float GetScaleValue(ResolutionMulltiplier multiplier)
        {
            switch(multiplier)
            {
                case ResolutionMulltiplier.Full:
                    return 1f;
                case ResolutionMulltiplier.Half:
                    return 0.5f;
                case ResolutionMulltiplier.Third:
                    return 0.33f;
                case ResolutionMulltiplier.Quarter:
                    return 0.25f;
                default:
                    return 0.5f; // default to half res
            }
        }

        private void OnEnable()
        {
            s_Enabled.Remove(this);
            s_Enabled.Add(this);
        }

        private void OnDisable()
        {
            s_Enabled.Remove(this);
        }
    }
}
