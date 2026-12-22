using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModLab.Editor
{
    public static class LiveLevel
    {
        const string Path="Assets/Scenes/SampleScene.unity";
        const string Materials="Assets/Scenes/RangeMaterials";
        [MenuItem("Mod Lab/Open playable level")]
        public static void Open() {
            if(EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) {
                var level=EditorSceneManager.OpenScene(Path);
                Selection.activeGameObject=level.GetRootGameObjects().FirstOrDefault(o=>o.name=="Outdoor test range");
                SceneView.lastActiveSceneView?.LookAt(new Vector3(0,1,1),Quaternion.Euler(28,12,0),16);
            }
        }

        public static void Bake()
        {
            if(!Application.isBatchMode) throw new InvalidOperationException();
            var scene=EditorSceneManager.OpenScene(Path);
            if(!scene.GetRootGameObjects().Any(o=>o.name=="Outdoor test range")) {
                if(!AssetDatabase.IsValidFolder(Materials)) AssetDatabase.CreateFolder("Assets/Scenes","RangeMaterials");
                Playground.Create(scene);
                var root=scene.GetRootGameObjects().Single(o=>o.name=="Outdoor test range");
                int i=0;
                foreach(Transform item in root.transform) {
                    item.gameObject.AddComponent<LevelItem>().key="range-"+(++i).ToString("D3");
                    var renderer=item.GetComponent<Renderer>();
                    var mat=renderer.sharedMaterial;
                    if(!AssetDatabase.Contains(mat)) {
                        mat.name="Surface-"+ColorUtility.ToHtmlStringRGB(mat.color);
                        string asset=Materials+"/"+mat.name+".mat";
                        if(!File.Exists(asset)) AssetDatabase.CreateAsset(mat,asset);
                        else renderer.sharedMaterial=AssetDatabase.LoadAssetAtPath<Material>(asset);
                    }
                }
                var camera=scene.GetRootGameObjects().Single(o=>o.GetComponent<Camera>());
                camera.transform.SetPositionAndRotation(new Vector3(0,3,-10),Quaternion.Euler(9,0,0));
                EditorSceneManager.MarkSceneDirty(scene);
                if(!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save playground");
                AssetDatabase.SaveAssets();
            }
            Export();
        }

        [MenuItem("Mod Lab/Assign missing level IDs")]
        public static void Assign()
        {
            var level=SceneManager.GetActiveScene();
            if(level.path!=Path) throw new InvalidOperationException("Open the playable level first.");
            var used=level.GetRootGameObjects().SelectMany(o=>o.GetComponentsInChildren<LevelItem>(true)).Select(o=>o.key).ToHashSet();
            int next=1;
            foreach(var root in level.GetRootGameObjects()) foreach(var r in root.GetComponentsInChildren<MeshRenderer>(true)) {
                if(!r.TryGetComponent<LevelItem>(out var item)) item=Undo.AddComponent<LevelItem>(r.gameObject);
                if(!string.IsNullOrWhiteSpace(item.key)) continue;
                while(used.Contains("range-"+next.ToString("D3"))) next++;
                Undo.RecordObject(item,"Assign mod ID");
                item.key="range-"+(next++).ToString("D3");
                PrefabUtility.RecordPrefabInstancePropertyModifications(item);
                EditorUtility.SetDirty(item);
            }
            EditorSceneManager.MarkSceneDirty(level);
        }

        public static void ConvertCrates()
        {
            if(!Application.isBatchMode) throw new InvalidOperationException();
            const string file="Assets/Scenes/MovableCrate.prefab";
            if(File.Exists(file)) { Export(); return; }
            var scene=EditorSceneManager.OpenScene(Path);
            var root=scene.GetRootGameObjects().Single(o=>o.name=="Outdoor test range");
            var originals=root.GetComponentsInChildren<LevelItem>().Where(i=>i.name=="Movable crate").ToArray();
            if(originals.Length!=6 || originals.Any(i=>!i.GetComponent<Rigidbody>() || PrefabUtility.IsPartOfPrefabInstance(i)))
                throw new InvalidDataException("Unexpected crate setup");
            var model=UnityEngine.Object.Instantiate(originals[0].gameObject);
            model.name="Movable crate";
            model.transform.position=Vector3.zero;
            model.GetComponent<LevelItem>().key="";
            model.GetComponent<LevelItem>().family="prefab:Crate";
            var prefab=PrefabUtility.SaveAsPrefabAsset(model,file);
            UnityEngine.Object.DestroyImmediate(model);
            foreach(var original in originals) {
                var instance=(GameObject)PrefabUtility.InstantiatePrefab(prefab,root.transform);
                instance.name="Movable crate";
                instance.transform.position=original.transform.position;
                instance.transform.SetSiblingIndex(original.transform.GetSiblingIndex());
                instance.GetComponent<LevelItem>().key=original.key;
                PrefabUtility.RecordPrefabInstancePropertyModifications(instance.transform);
                PrefabUtility.RecordPrefabInstancePropertyModifications(instance.GetComponent<LevelItem>());
                PrefabUtility.RecordPrefabInstancePropertyModifications(instance);
                UnityEngine.Object.DestroyImmediate(original.gameObject);
            }
            EditorSceneManager.MarkSceneDirty(scene);
            if(!EditorSceneManager.SaveScene(scene)) throw new IOException("Prefab conversion failed");
            Export();
        }

        public static void Export()
        {
            var scene=EditorSceneManager.OpenScene(Path);
            var items=scene.GetRootGameObjects().SelectMany(o=>o.GetComponentsInChildren<LevelItem>(true)).ToArray();
            if(items.Length==0 || items.GroupBy(i=>i.key).Any(g=>g.Count()!=1 || string.IsNullOrWhiteSpace(g.Key)))
                throw new InvalidDataException("Missing or duplicate LevelItem IDs");
            var output=Environment.GetEnvironmentVariable("MODLAB_CATALOG");
            if(!string.IsNullOrEmpty(output)) {
                File.WriteAllLines(output,items.Select(i=>{
                    var r=i.GetComponent<Renderer>();
                    var t=i.transform;
                    return $"{i.key} {i.name} {i.family} position {t.position:F2} scale {t.lossyScale:F2} material {(r && r.sharedMaterial?r.sharedMaterial.name:"none")}";
                }));
            }
            Debug.Log("MODLAB_LEVEL_OK "+items.Length);
        }
    }
}
