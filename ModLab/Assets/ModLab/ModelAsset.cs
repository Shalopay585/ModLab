#if MODLAB_DIRECT || MODLAB_MODEL_TEST
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
#if !MODLAB_SUPERVISOR && !MODLAB_MODEL_HOST
using UnityEngine;
using Object = UnityEngine.Object;
#endif

namespace ModLab
{
    // Same bounded reader in the host, supervisor and player. No native scene or image parser.
    internal static class ModelAsset
    {
        public const int Limit = 24 * 1024 * 1024;
        public static byte[][] Unpack(string[] ids,string[] fields,int start)
        {
            if (ids.Length>10 || start<1 || fields.Length!=start+ids.Length)
                throw new InvalidDataException("Invalid model package.");
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var data=new byte[ids.Length][];
            for (int i=0;i<ids.Length;i++) {
                if (string.IsNullOrEmpty(ids[i]) || ids[i].Length>32 || !unique.Add(ids[i]) ||
                    !System.Text.RegularExpressions.Regex.IsMatch(ids[i],@"\A[A-Za-z][A-Za-z0-9_]*\z"))
                    throw new InvalidDataException("Invalid model identifier.");
                data[i]=Convert.FromBase64String(fields[start+i]);
                Verify(data[i]);
            }
            return data;
        }
        public static string[] Verify(byte[] data)
        {
            using var r = new BinaryReader(new MemoryStream(data, false));
            if (data.Length > Limit || r.ReadUInt32() != 0x314C444D)
                throw new InvalidDataException("Invalid model header.");
            int Count(int max) {
                int n = r.ReadInt32();
                if (n < 1 || n > max) throw new InvalidDataException("Model budget exceeded.");
                return n;
            }
            float Value(float bound) {
                float n = r.ReadSingle();
                if (!(Math.Abs(n) <= bound)) throw new InvalidDataException("Invalid model coordinate.");
                return n;
            }
            int materials = Count(16);
            for (int i=0; i<materials; ++i) {
                int size = Count(1024);
                if (size < 64 || (size & (size-1)) != 0) throw new InvalidDataException("Invalid model map.");
                r.BaseStream.Seek(size * size * 12, SeekOrigin.Current);
            }
            int count = Count(128), left = 360000;
            var names = new string[count];
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i=0; i<count; ++i) {
                var bytes = r.ReadBytes(Count(32));
                foreach (byte b in bytes)
                    if (!(b>='A' && b<='Z' || b>='a' && b<='z' || b>='0' && b<='9' || b=='_'))
                        throw new InvalidDataException("Invalid part name.");
                names[i] = Encoding.ASCII.GetString(bytes);
                int parent = r.ReadInt32(), mat = r.ReadInt32();
                if (!unique.Add(names[i]) || parent < -1 || parent >= i || mat < 0 || mat >= materials)
                    throw new InvalidDataException("Invalid model hierarchy.");
                for (int j=0;j<3;j++) Value(200);
                int n = Count(left);
                left -= n;
                if (n%3!=0) throw new InvalidDataException("Incomplete model triangles.");
                for (int j=0;j<n;j++) {
                    for (int a=0;a<3;a++) Value(200);
                    for (int a=0;a<2;a++) {
                        float x=Value(1.001f), y=Value(1.001f), z=Value(1.001f);
                        float sq=x*x+y*y+z*z;
                        if (sq<.98f || sq>1.02f) throw new InvalidDataException("Invalid model normal or tangent.");
                    }
                    if (Math.Abs(Value(1))!=1) throw new InvalidDataException("Invalid tangent sign.");
                    Value(128); Value(128);
                }
            }
            if (r.BaseStream.Position!=data.Length) throw new InvalidDataException("Trailing model data.");
            return names;
        }

#if !MODLAB_SUPERVISOR && !MODLAB_MODEL_HOST
        internal static GameObject Spawn(GameObject source, Transform parent, string id)
        {
            var copy=Object.Instantiate(source,parent,false);
            copy.name=id;
            copy.SetActive(true);
            return copy;
        }

        internal static GameObject Load(byte[] data, string id, Transform parent, Material surface,
                                        Action<Object> own, Action<long> reserve)
        {
            Verify(data);
            reserve(data.LongLength * 2);
            using var r = new BinaryReader(new MemoryStream(data, false));
            r.ReadUInt32();
            T Track<T>(T x) where T:Object { own(x); return x; }
            var materials = new Material[r.ReadInt32()];
            for (int i=0;i<materials.Length;i++) {
                int size = r.ReadInt32();
                Texture2D Map(string name, bool linear) {
                    var tex=Track(new Texture2D(size,size,TextureFormat.RGBA32,true,linear));
                    tex.name=id+" "+i+" "+name;
                    tex.SetPixelData(r.ReadBytes(size*size*4),0);
                    tex.Apply(true,true);
                    return tex;
                }
                var m=materials[i]=Track(new Material(surface));
                m.name=id+" "+i;
                m.SetColor("_BaseColor",Color.white);
                m.SetTexture("_BaseMap",Map("Color",false));
                m.SetTextureScale("_BaseMap",Vector2.one);
                m.SetTextureOffset("_BaseMap",Vector2.zero);
                m.SetTexture("_BumpMap",Map("Normal",true));
                m.SetTexture("_MetallicGlossMap",Map("MetalSmooth",true));
                m.SetFloat("_Smoothness",1);
                m.SetFloat("_Metallic",1);
                m.SetFloat("_BumpScale",1);
                m.EnableKeyword("_NORMALMAP");
                m.EnableKeyword("_METALLICSPECGLOSSMAP");
            }
            Vector3 V() => new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
            var root = new GameObject(id);
            root.transform.SetParent(parent,false);
            var nodes = new Transform[r.ReadInt32()];
            for (int i=0;i<nodes.Length;i++) {
                var go = new GameObject(Encoding.ASCII.GetString(r.ReadBytes(r.ReadInt32())));
                int up=r.ReadInt32(), slot=r.ReadInt32();
                nodes[i]=go.transform;
                go.transform.SetParent(up<0?root.transform:nodes[up],false);
                go.transform.localPosition=V();
                int n=r.ReadInt32();
                var pos=new Vector3[n]; var normals=new Vector3[n]; var tangents=new Vector4[n];
                var uv=new Vector2[n]; var indices=new int[n];
                for (int j=0;j<n;j++) {
                    pos[j]=V(); normals[j]=V();
                    var t=V();
                    tangents[j]=new Vector4(t.x,t.y,t.z,r.ReadSingle());
                    uv[j]=new Vector2(r.ReadSingle(),r.ReadSingle());
                    indices[j]=j;
                }
                var mesh=Track(new Mesh());
                mesh.name=go.name;
                if(n>65535) mesh.indexFormat=UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.vertices=pos; mesh.normals=normals; mesh.tangents=tangents; mesh.uv=uv;
                mesh.triangles=indices;
                go.AddComponent<MeshFilter>().sharedMesh=mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial=materials[slot];
            }
            return root;
        }
#endif
    }
}
#endif
