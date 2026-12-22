#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
#if UNITY_5_3_OR_NEWER
using UnityEngine;
using UnityEngine.InputSystem;
#endif

namespace ModLab
{
    // Build-time discovery supplies the other half in the disposable project only.
    internal static partial class Router
    {
        static partial void Resolve(string id,string signature,int args,int fields,ref bool valid,ref string parameters);
        static readonly Dictionary<(object,string),GameCode.Instance> instances=new Dictionary<(object,string),GameCode.Instance>();
        static readonly Dictionary<string,GameCode> programs=new Dictionary<string,GameCode>();
        static readonly Dictionary<string,ModApi> owners=new Dictionary<string,ModApi>();
        static ModApi current;
        public static bool Active=>current!=null;
        public static string Fault {get;private set;}
        public static bool Matches(string id)=>programs.ContainsKey(id);
        public static Number Pack(int value)=>new Number(value);
        public static Number Pack(float value)=>new Number(value);
        public static Number Pack(bool value)=>value;
#if UNITY_5_3_OR_NEWER
        public static Number Pack(Vector3 v)=>new Number(v.x,v.y,v.z);
#endif
        public static string[] Validate(string id,string signature,int args,int fields)
        {
            if(id==ObjectRecipe.Entry) {
                if(signature!=ObjectRecipe.Signature || args!=ObjectRecipe.Inputs.Length || fields!=0)
                    throw new InvalidDataException("Incompatible object API.");
                return ObjectRecipe.Inputs;
            }
            bool valid=false;
            string parameters="";
            Resolve(id,signature,args,fields,ref valid,ref parameters);
            if(!valid) throw new InvalidDataException("Unknown method or incompatible game version.");
            return parameters.Length==0?Array.Empty<string>():parameters.Split(',');
        }
        public static void Stop()
        {
            current=null;
            instances.Clear();
            programs.Clear(); owners.Clear();
            Fault=null;
        }
        public static void Activate(GameCode code)
        {
            if(code.IsAddition) throw new InvalidDataException("Additive mods have no replacement target.");
            Validate(code.Target,code.Signature,code.Arguments,code.BaseFields);
            Stop();
            programs.Add(code.Target,code);
            current=new ModApi();
        }
        public static void ActivateAll(IEnumerable<ModSet> sets)
        {
            Stop();
            foreach(var set in sets) {
                foreach(var p in set.Parts) if(!p.IsAddition) {
                    Validate(p.Target,p.Signature,p.Arguments,p.BaseFields);
                    programs.Add(p.Target,p); owners.Add(p.Target,set.Api);
                }
                current=set.Api;
            }
        }
        public static void Activate(ModSet set)
        {
            foreach(var p in set.Parts) Validate(p.Target,p.Signature,p.Arguments,p.BaseFields);
            Stop();
            foreach(var p in set.Parts) if(!p.IsAddition) programs.Add(p.Target,p);
            current=set.Api;
        }
#if UNITY_5_3_OR_NEWER
        internal static bool KeyState(int key,GameCode.Op op)
        {
            if(key<97 || key>122 || Keyboard.current==null) return false;
            var button=Keyboard.current[(Key)((int)Key.A+key-97)];
            return op==GameCode.Op.Key?button.isPressed:op==GameCode.Op.Pressed?button.wasPressedThisFrame:button.wasReleasedThisFrame;
        }
#endif
        public static bool Run(string target,object owner,Number[] args,Number[] fields,out Number value)
        {
            try {
                if(!instances.TryGetValue((owner,target),out var vm)) {
                    vm=new GameCode.Instance(programs[target],owners.TryGetValue(target,out var api)?api:current);
                    instances.Add((owner,target),vm);
                }
#if UNITY_5_3_OR_NEWER
                value=vm.Run(args,fields,Time.time,Time.deltaTime,KeyState);
#else
                value=vm.Run(args,fields,0,0,(key,edge)=>false);
#endif
                return true;
            } catch(Exception e) {
                Stop();
                Fault="Mod disabled. "+e.Message;
                value=default;
                return false;
            }
        }
    }
}
