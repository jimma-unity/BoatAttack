using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

[ExecuteAlways]
public class CloudRenderer : MonoBehaviour
{
    public Mesh[] cloudMeshes;
    public Material cloudMaterial;
    public ParticleSystem ps;

    private NativeArray<ParticleSystem.Particle> particles;
    private MaterialPropertyBlock[] mpbs;
    
    void UnregisterDelegates()
    {
        RenderPipelineManager.beginCameraRendering -= RenderPipelineManagerOnbeginCameraRendering;
    }
    
    private void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += RenderPipelineManagerOnbeginCameraRendering;
        
        var main = ps.main;
        particles = new NativeArray<ParticleSystem.Particle>(main.maxParticles, Allocator.Persistent);
        mpbs = new MaterialPropertyBlock[main.maxParticles];
        for (var index = 0; index < mpbs.Length; index++)
        {
            mpbs[index] = new MaterialPropertyBlock();
        }
    }

    private void OnDisable()
    {
        UnregisterDelegates();

        particles.Dispose();
    }

    private void OnDestroy()
    {
        UnregisterDelegates();
    }

    private void RenderPipelineManagerOnbeginCameraRendering(ScriptableRenderContext context, Camera camera)
    {
        DrawClouds(camera);
    }
    
    public void DrawClouds(Camera camera)
    {
        if (!cloudMaterial || cloudMeshes == null || cloudMeshes.Length == 0) return;
        
        var camPos = camera.transform.position;
        var aliveCount = ps.GetParticles(particles);

        for (var index = 0; index < aliveCount; index++)
        {
            var particle = particles[index];
            if (particle.remainingLifetime <= 0.001f) continue;

            var pos = particle.position * SkyboxSystem.SkyboxScale + camPos * (1 - SkyboxSystem.SkyboxScale);

            var q = Quaternion.LookRotation(particle.position - camPos);

            // Pick the look from the particle's own seed. Don't use UnityEngine.Random here: seeding it
            // on every camera render makes the rest of the game's random numbers repeat.
            var seed = particle.randomSeed;
            var mesh = cloudMeshes[seed % (uint)cloudMeshes.Length];

            var scale = particle.startSize3D;
            if ((seed >> 16 & 1) == 0) scale.x = -scale.x;

            mpbs[index].SetVector("_BA_CloudData", new Vector4(scale.x, 0f, 0f, particle.GetCurrentColor(ps).a / 255f));
            
            Graphics.DrawMesh(mesh, Matrix4x4.TRS(pos, q, scale * SkyboxSystem.SkyboxScale),
                cloudMaterial, LayerMask.NameToLayer("3DSkybox"), camera, 0, mpbs[index], false, false, false);
        }
    }
}
