using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModLab
{
    internal sealed class LevelSession : IDisposable
    {
        readonly LabPlayer player;
        readonly List<WorldRuntime> worlds=new List<WorldRuntime>();
        readonly List<ModelFactory> models=new List<ModelFactory>();
        Spellbook spells;
        TrustedTraversal traversal;
#if MODLAB_DIRECT && !UNITY_EDITOR
        DirectGroup direct;
#endif
        internal void DrawHud(GameplayHud panel) {
#if MODLAB_DIRECT && !UNITY_EDITOR
            if(direct==null || !direct.HandlesSpells) panel.Line(spells.Display);
            direct?.DrawHud(panel);
#else
            panel.Line(spells.Display);
#endif
        }
        Scene level;
        string environment="";
        string destination;
        Vector3 spawn=LabPlayer.DefaultSpawn;
        float yaw;
        public List<Rigidbody> Props {get;private set;}
        public LevelSession(Scene scene,LabPlayer actor)
        {
            level=scene; player=actor;
            Props=Bodies(scene);
            spells=new Spellbook(player.View,Array.Empty<Element>(),1);
        }
        static List<Rigidbody> Bodies(Scene level)=>level.GetRootGameObjects().SelectMany(o=>o.GetComponentsInChildren<Rigidbody>()).Where(r=>r.gameObject.activeInHierarchy).ToList();
        public void Tick()
        {
            foreach(var world in worlds) world.Tick(player);
            foreach(var model in models) model.Tick();
#if MODLAB_DIRECT && !UNITY_EDITOR
            direct?.TickLighting();
            if(direct==null || !direct.HandlesSpells)
#endif
                spells.Tick();
        }

        // Stage a new additive copy of the level, leaving the active copy intact until
        // placement, resources and all scripts validate. The player stays in its own scene.
        public async Task Replace(List<(Manifest data,ModSet code)> next)
        {
            string key=string.Join("|",next.Where(p=>p.data.content.ChangesLevel || p.data.Direct).Select(p=>p.data.id));
            var levels=next.Where(p=>p.data.AddsScene || p.data.ReplacesScene).Select(p=>p.data).ToArray();
            if(levels.Length>1) throw new InvalidOperationException("Select a single destination.");
            var map=levels.FirstOrDefault();
            string target=map!=null && map.AddsScene?map.Identity():null;
            if(next.Any(p=>!p.data.AppliesTo(target))) throw new InvalidOperationException("Wrong scene scope.");
            var point=map?.spawn;
            bool hasSpawn=point!=null && point.Length==4;
            var start=hasSpawn?new Vector3(point[0],point[1],point[2]):LabPlayer.DefaultSpawn;
            float facing=hasSpawn?point[3]:0;
            bool travel=target!=destination || start!=spawn || facing!=yaw;
            bool reload=environment!=key || travel;
            Scene staged=level;
            var original=player.Position;
            var deferred=new List<GameObject>();
            var layers=new List<ModelFactory>();
            var scripts=new List<WorldRuntime>();
            Spellbook book=null;
            TrustedTraversal extension=null;
#if MODLAB_DIRECT && !UNITY_EDITOR
            DirectGroup candidate=null;
            bool switched=false;
            DirectInstance.SharedState rollback=null;
#endif
            bool committed=false;
            try {
                if(reload) {
                    bool useBake=map!=null && map.ReplacesScene && map.baked;
                    await SceneManager.LoadSceneAsync(useBake?"BakedPlayground":"SampleScene",LoadSceneMode.Additive);
                    staged=SceneManager.GetSceneAt(SceneManager.sceneCount-1);
                    if(staged==level || !staged.isLoaded) throw new InvalidOperationException("Could not stage a level.");
                    foreach(var obj in staged.GetRootGameObjects()) {
                        if(obj.GetComponent<Camera>()) obj.SetActive(false);
                        if((target!=null || next.Any(p=>p.data.content.fresh)) && obj.name=="Outdoor test range") obj.SetActive(false);
                    }
                    var levelItems=staged.GetRootGameObjects().SelectMany(o=>o.GetComponentsInChildren<LevelItem>(true)).ToDictionary(o=>o.key);
                    foreach(var pair in next.Where(p=>p.data.content.ChangesLevel)) {
                        var root=new GameObject(pair.data.title);
                        SceneManager.MoveGameObjectToScene(root,staged);
                        var factory=new ModelFactory(player.View,pair.code.Api);
                        layers.Add(factory);
                        factory.Build(staged,root.transform,pair.data.content,levelItems);
                    }
                    foreach(var old in level.GetRootGameObjects()) if(old.activeSelf) {deferred.Add(old);old.SetActive(false);}
#if MODLAB_DIRECT && !UNITY_EDITOR
                    if(next.Any(p=>p.data.Direct)) {
                        rollback=new DirectInstance.SharedState(player.View);
                        direct?.Baseline.Restore();
                        SceneManager.SetActiveScene(staged);
                        switched=true;
                        candidate=new DirectGroup();
                        foreach(var pair in next.Where(p=>p.data.Direct).OrderByDescending(p=>p.data.AddsScene || p.data.ReplacesScene))
                            candidate.Add(pair.data,player.View,staged);
                    }
#endif
                    if(!player.TryPlace(travel?start:original,travel))
                        throw new InvalidOperationException("No safe player location.");
                    // Keep the resolved landing point for falls inside this map.
                    if(travel) start=player.Position;
                }
                var props=reload?Bodies(staged):Props;
                if(next.Any(p=>p.data.content.traversal)) extension=new TrustedTraversal(player.View.parent.parent);
                book=new Spellbook(player.View,next.SelectMany(p=>p.data.content.parts),spells.Selection);
#if MODLAB_DIRECT && !UNITY_EDITOR
                book.Bind((reload?candidate:direct)?.Spells,spells.SelectedKey);
#endif
                if(reload) SceneManager.SetActiveScene(staged);
                foreach(var pair in next) if(pair.code.World!=null) scripts.Add(new WorldRuntime(pair.code,props));
                Router.ActivateAll(next.Select(p=>p.code));
                foreach(var old in worlds) old.Dispose();
                worlds.Clear(); worlds.AddRange(scripts);
                spells.Dispose(); spells=book;
                traversal?.Dispose(); traversal=extension; player.Extension=extension?.Motion;
#if MODLAB_DIRECT && !UNITY_EDITOR
                if(candidate==null) player.ResetView();
                if(reload) {
                    if(direct!=null) {
                        var desired=candidate==null?null:new DirectInstance.SharedState(player.View);
                        // Run the old teardown with its own scene active.
                        SceneManager.SetActiveScene(level);
                        direct.Dispose();
                        SceneManager.SetActiveScene(staged);
                        if(desired!=null) desired.Restore();
                        else player.ResetView();
                    }
                    direct=candidate;
                    direct?.Start();
                }
#else
                player.ResetView();
#endif
                var previous=level;
                Props=props;
                if(reload) {
                    foreach(var model in models) model.Dispose();
                    models.Clear(); models.AddRange(layers);
                    level=staged; environment=key;
                    destination=target;
                    spawn=hasSpawn?new Vector3(point[0],point[1],point[2]):LabPlayer.DefaultSpawn;
                    yaw=facing;
                    if(travel) player.CommitSpawn(start,yaw,true);
                } else {
                    int index=0;
                    foreach(var pair in next.Where(p=>p.data.content.ChangesLevel)) models[index++].Bind(pair.code.Api);
                }
                committed=true;
                if(reload) await SceneManager.UnloadSceneAsync(previous);
            } finally {
                if(!committed) {
#if MODLAB_DIRECT && !UNITY_EDITOR
                    candidate?.Dispose();
                    if(switched) SceneManager.SetActiveScene(level);
                    rollback?.Restore();
#endif
                    foreach(var w in scripts) w.Dispose();
                    foreach(var model in layers) model.Dispose();
                    book?.Dispose(); extension?.Dispose();
                    foreach(var obj in deferred) obj.SetActive(true);
                    if(reload && staged!=level && staged.isLoaded) {
                        SceneManager.SetActiveScene(level);
                        foreach(var obj in staged.GetRootGameObjects()) obj.SetActive(false);
                        player.MoveTo(original);
                        await SceneManager.UnloadSceneAsync(staged);
                    }
                }
            }
        }
        public void Dispose()
        {
#if MODLAB_DIRECT && !UNITY_EDITOR
            direct?.Dispose();
#endif
            Router.Stop();
            spells?.Dispose(); traversal?.Dispose(); player.Extension=null;
            foreach(var w in worlds) w.Dispose();
            foreach(var model in models) model.Dispose();
        }
    }
}
