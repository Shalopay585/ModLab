using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModLab.Editor
{
    public static class LiveBuild
    {
        public static void Package()
        {
            var dest=Environment.GetEnvironmentVariable("MODLAB_PLAYER");
            if(!Application.isBatchMode || !Path.IsPathRooted(dest) || Directory.Exists(dest) ||
                !File.Exists("Assets/Gameplay/GeneratedRoutes.cs")) throw new InvalidOperationException("Use Build-Live.ps1");
            LiveLevel.Export();
            if(File.Exists("Assets/Gameplay/GameHooks.cs")) {
                // Generated only in the build snapshot. Keep real material usages in
                // Resources so URP retains the exact keyword sets needed at runtime.
                string[] features={"_NORMALMAP","_METALLICSPECGLOSSMAP","_OCCLUSIONMAP","_PARALLAXMAP","_EMISSION"};
                string[] slots={"_BumpMap","_MetallicGlossMap","_OcclusionMap","_ParallaxMap","_EmissionMap"};
                const string swatch="Assets/ModLab/Resources/ModSwatch.asset";
                var placeholder=AssetDatabase.LoadAssetAtPath<Texture2D>(swatch);
                if(!placeholder) {
                    placeholder=new Texture2D(2,2,TextureFormat.RGBA32,false,true);
                    placeholder.Apply();
                    AssetDatabase.CreateAsset(placeholder,swatch);
                    AssetDatabase.SaveAssets();
                }
                for(int mask=1;mask<32;mask++) {
                    var template=new Material(Resources.Load<Material>("LabSurface"));
                    for(int bit=0;bit<features.Length;bit++) if((mask&(1<<bit))!=0) {
                        template.SetTexture(slots[bit],placeholder);
                        template.EnableKeyword(features[bit]);
                    }
                    template.SetFloat("_Smoothness",1f);
                    template.SetFloat("_Metallic",1f);
                    template.SetFloat("_Parallax",.013f);
                    template.SetColor("_EmissionColor",(mask&16)!=0?Color.white:Color.black);
                    string name=mask==31?"ModPBR":"ModPBR"+mask;
                    string path="Assets/ModLab/Resources/"+name+".mat";
                    if(AssetDatabase.LoadAssetAtPath<Material>(path)) AssetDatabase.DeleteAsset(path);
                    AssetDatabase.CreateAsset(template,path);
                    var asset=AssetDatabase.LoadAssetAtPath<Material>(path);
                    for(int bit=0;bit<features.Length;bit++) if((mask&(1<<bit))!=0) {
                        asset.SetTexture(slots[bit],placeholder);
                        asset.EnableKeyword(features[bit]);
                    }
                    if((mask&16)!=0) asset.globalIlluminationFlags=MaterialGlobalIlluminationFlags.RealtimeEmissive;
                    EditorUtility.SetDirty(asset);
                }
                AssetDatabase.SaveAssets();
                var full=Resources.Load<Material>("ModPBR");
                if(!full || features.Any(k=>!full.IsKeywordEnabled(k))) throw new InvalidOperationException("Missing PBR keywords.");
                Debug.Log("MODLAB_PBR "+string.Join(" ",full.shaderKeywords));
            }
            var levels=new[]{"Assets/ModLab/Bootstrap.unity","Assets/Scenes/SampleScene.unity"};
            if(Environment.GetEnvironmentVariable("MODLAB_BAKE")=="1") levels=levels.Append(SourceLighting.Level).ToArray();
            var defines=File.Exists("Assets/Gameplay/GameHooks.cs")?new[]{"MODLAB_LIVE","MODLAB_DIRECT"}:new[]{"MODLAB_LIVE"};
            if(Environment.GetEnvironmentVariable("MODLAB_PRISM")=="1") defines=defines.Append("MODLAB_PRISM").ToArray();
            var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes=levels,
                locationPathName=Path.Combine(dest,"ModLab.exe"),target=BuildTarget.StandaloneWindows64,
                extraScriptingDefines=defines,options=BuildOptions.StrictMode
            });
            if(report.summary.result!=BuildResult.Succeeded) throw new Exception("Packaging failed.");
            Debug.Log("MODLAB_LIVE_READY");
        }

        // Import only verified data from our own test job into an unsaved batch scene.
        public static void CheckDesign()
        {
            if(!Application.isBatchMode) throw new InvalidOperationException();
            LiveLevel.Export();
            var scene=SceneManager.GetActiveScene();
            var folder=Environment.GetEnvironmentVariable("MODLAB_DESIGN");
            if(string.IsNullOrEmpty(folder)) return;
            var data=JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(folder,"manifest.json")));
            var code=data.VerifyCode(File.ReadAllBytes(Path.Combine(folder,"gameplay.logic")));
            var root=new GameObject("Temporary model test");
            var level=scene.GetRootGameObjects().SelectMany(o=>o.GetComponentsInChildren<LevelItem>()).ToDictionary(i=>i.key);
            if(data.content.fresh)
                scene.GetRootGameObjects().Single(o=>o.name=="Outdoor test range").SetActive(false);
            var factory=new ModelFactory(root.transform,code.Api);
            factory.Build(scene,root.transform,data.content,level);
            if(data.content.fresh) {
                Physics.SyncTransforms();
                if(!Physics.Raycast(new Vector3(0,.2f,-7),Vector3.down,out var hit,120) ||
                   !hit.transform.IsChildOf(root.transform) || hit.normal.y<.72f)
                    throw new InvalidDataException("No generated floor below the start point.");
                Debug.Log("MODLAB_FLOOR_OK "+hit.transform.name);
            }
            var meshes=root.GetComponentsInChildren<MeshFilter>();
            var surfaces=root.GetComponentsInChildren<Renderer>().Select(r=>r.sharedMaterial).Distinct().ToArray();
            if(meshes.Length==0 || meshes.Any(m=>m.sharedMesh.vertexCount==0 || m.sharedMesh.uv.Length!=m.sharedMesh.vertexCount) ||
               surfaces.Any(m=>m==null || m.shader==null)) throw new InvalidDataException("Missing mesh, UVs or material");
            Debug.Log($"MODLAB_MODEL_OK {meshes.Length} meshes, {surfaces.Length} materials");
        }
    }
}
