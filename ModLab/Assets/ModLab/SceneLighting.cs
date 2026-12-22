#if MODLAB_DIRECT && !UNITY_EDITOR
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace ModLab
{
    // Low-frequency, single-bounce diffuse transport around the viewer. Each sample
    // measures a visible surface, then tests illumination there against current lights.
    // This complements specular reflection probes. It uses no lightmap or editor data.
    internal sealed class SceneLighting
    {
        const int Rays=128;
        readonly Vector3[] directions=new Vector3[Rays];
        Light[] lights;
        readonly float intensity;
        float next,refresh;
        bool initialized;
        SphericalHarmonicsL2 ambient,indirect;
        public SceneLighting(float strength) {
            intensity=Mathf.Clamp(strength,0,4);
            for(int i=0;i<Rays;i++) {
                float y=1-2*(i+.5f)/Rays, r=Mathf.Sqrt(1-y*y), a=i*2.3999632f;
                directions[i]=new Vector3(r*Mathf.Cos(a),y,r*Mathf.Sin(a));
            }
        }

        public void Tick(Scene scene,Vector3 eye) {
            if(Time.time<next || Time.timeScale==0 || scene!=SceneManager.GetActiveScene()) return;
            next=Time.time+.18f;
            if(lights==null || Time.time>=refresh) {
                lights=scene.GetRootGameObjects().SelectMany(o=>o.GetComponentsInChildren<Light>())
                    .Where(l=>l.isActiveAndEnabled && (l.type==LightType.Directional || l.type==LightType.Point || l.type==LightType.Spot))
                    .OrderByDescending(l=>l.type==LightType.Directional?float.MaxValue:l.intensity)
                    .Take(8).ToArray();
                refresh=Time.time+1;
            }
            if(!initialized) {
                ambient=RenderSettings.ambientProbe;
                RenderSettings.ambientMode=AmbientMode.Custom;
            }
            var bounce=new SphericalHarmonicsL2();
            foreach(var ray in directions) {
                if(!Physics.Raycast(eye,ray,out var hit,100,~0,QueryTriggerInteraction.Ignore)) continue;
                if(hit.collider.gameObject.scene!=scene || !hit.collider.TryGetComponent<Renderer>(out var renderer)) continue;
                var mat=renderer.sharedMaterial;
                if(!mat || !renderer.enabled) continue;
                var albedo=mat.HasProperty("_BaseColor")?mat.GetColor("_BaseColor"):Color.gray;
                if(QualitySettings.activeColorSpace==ColorSpace.Linear) albedo=albedo.linear;
                var incoming=Color.black;
                var point=hit.point+hit.normal*.035f;
                foreach(var light in lights) {
                    if(!light || !light.isActiveAndEnabled || light.intensity<=0) continue;
                    bool sun=light.type==LightType.Directional;
                    var toLight=sun?-light.transform.forward:light.transform.position-point;
                    float distance=sun?180:toLight.magnitude;
                    if(!sun && (distance>=light.range || distance<.01f)) continue;
                    var dir=toLight.normalized;
                    float weight=Vector3.Dot(dir,hit.normal);
                    if(weight<=0) continue;
                    if(light.type==LightType.Spot && Vector3.Dot(-dir,light.transform.forward)<Mathf.Cos(light.spotAngle*Mathf.Deg2Rad*.5f)) continue;
                    if(Physics.Raycast(point,dir,distance,~0,QueryTriggerInteraction.Ignore)) continue;
                    if(!sun) weight*=Mathf.Pow(1-distance/light.range,2)/(1+distance*distance);
                    incoming+=light.color*(weight*light.intensity*light.bounceIntensity);
                }
                Color radiance=albedo*incoming;
                if(mat.HasProperty("_EmissionColor") && mat.IsKeywordEnabled("_EMISSION")) radiance+=mat.GetColor("_EmissionColor");
                if(radiance.maxColorComponent>0)
                    bounce.AddDirectionalLight(ray,radiance,(4f*intensity/Rays)/Mathf.Max(1,radiance.maxColorComponent/8));
            }
            indirect=initialized?indirect*.65f+bounce*.35f:bounce;
            RenderSettings.ambientProbe=ambient+indirect;
            initialized=true;
        }
    }

    // Keep per-level render overrides out of the project asset and restore the previous
    // profile on transition or rollback, including when a plugin throws during Install.
    internal sealed class SceneQuality
    {
        readonly RenderPipelineAsset pipeline=QualitySettings.renderPipeline;
        readonly int level=QualitySettings.GetQualityLevel(), aa=QualitySettings.antiAliasing, sync=QualitySettings.vSyncCount;
        readonly int fps=Application.targetFrameRate, lod=QualitySettings.maximumLODLevel;
        readonly float distance=QualitySettings.shadowDistance, bias=QualitySettings.lodBias;
        readonly ShadowQuality shadows=QualitySettings.shadows;
        readonly ShadowResolution resolution=QualitySettings.shadowResolution;
        readonly bool reflections=QualitySettings.realtimeReflectionProbes;
        public void Restore() {
            if(level!=QualitySettings.GetQualityLevel()) QualitySettings.SetQualityLevel(level);
            if(QualitySettings.renderPipeline!=pipeline) QualitySettings.renderPipeline=pipeline;
            if(aa!=QualitySettings.antiAliasing) QualitySettings.antiAliasing=aa;
            if(sync!=QualitySettings.vSyncCount) QualitySettings.vSyncCount=sync;
            Application.targetFrameRate=fps;
            QualitySettings.shadowDistance=distance;QualitySettings.shadows=shadows;
            QualitySettings.shadowResolution=resolution;QualitySettings.lodBias=bias;
            QualitySettings.maximumLODLevel=lod;QualitySettings.realtimeReflectionProbes=reflections;
        }
    }
}
#endif
