using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace ModLab.Editor
{
    // Only ever operates on the trusted, copied level in the disposable player project.
    public static class SourceLighting
    {
        public const string Level="Assets/Scenes/BakedPlayground.unity";
        const string Set="Assets/Scenes/PlaygroundProbes.asset";
        public static void Bake() {
            if(!Application.isBatchMode || !File.Exists("Assets/Gameplay/GeneratedRoutes.cs") ||
               !File.Exists("Assets/Gameplay/GameHooks.cs") || Environment.GetEnvironmentVariable("MODLAB_BAKE")!="1")
                throw new InvalidOperationException("Use the offline build snapshot.");
            var pipeline=AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/Settings/PC_RPAsset.asset");
            var serialized=new SerializedObject(pipeline);
            serialized.FindProperty("m_LightProbeSystem").intValue=1;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(pipeline);
            if(!File.Exists(Level) && !AssetDatabase.CopyAsset("Assets/Scenes/SampleScene.unity",Level))
                throw new IOException("Could not create the isolated lighting copy.");
            var scene=EditorSceneManager.OpenScene(Level);
            var set=AssetDatabase.LoadAssetAtPath<ProbeVolumeBakingSet>(Set);
            if(!set) {
                set=ScriptableObject.CreateInstance<ProbeVolumeBakingSet>();
                set.minDistanceBetweenProbes=1.5f;
                set.simplificationLevels=2;
                AssetDatabase.CreateAsset(set,Set);
            }
            string guid=AssetDatabase.AssetPathToGUID(Level);
            if(!set.sceneGUIDs.Contains(guid) && !set.TryAddScene(guid)) throw new InvalidOperationException("Baking set conflict.");
            EditorUtility.SetDirty(set);
            var settings=new LightingSettings {
                bakedGI=true,realtimeGI=false,lightmapper=LightingSettings.Lightmapper.ProgressiveCPU,
                lightmapResolution=5,lightmapMaxSize=1024,directSampleCount=16,indirectSampleCount=32,
                environmentSampleCount=32,maxBounces=2,minBounces=1,mixedBakeMode=MixedLightingMode.IndirectOnly
            };
            Lightmapping.lightingSettings=settings;
            foreach(var root in scene.GetRootGameObjects()) {
                foreach(var light in root.GetComponentsInChildren<Light>())
                    if(light.type==LightType.Directional) light.lightmapBakeType=LightmapBakeType.Mixed;
                foreach(var mesh in root.GetComponentsInChildren<MeshRenderer>()) {
                    if(mesh.GetComponentInParent<Rigidbody>() || mesh.bounds.size.sqrMagnitude<.5f) continue;
                    GameObjectUtility.SetStaticEditorFlags(mesh.gameObject,StaticEditorFlags.ContributeGI);
                    mesh.receiveGI=ReceiveGI.Lightmaps;
                }
            }
            var volume=UnityEngine.Object.FindAnyObjectByType<ProbeVolume>();
            if(!volume) volume=new GameObject("Playground irradiance").AddComponent<ProbeVolume>();
            volume.transform.position=new Vector3(0,5,0);volume.size=new Vector3(54,16,54);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            if(!Lightmapping.Bake() || LightmapSettings.lightmaps.Length==0) throw new InvalidOperationException("Source lightmap bake failed.");
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("MODLAB_BAKE_READY "+LightmapSettings.lightmaps.Length+" lightmaps, probes "+set.sceneGUIDs.Count+" scene(s)");
        }
    }
}
