using ModLab;
using System.Numerics;

// Mirror ModelFactory's transform order on plain data. The client still owns physics
// clearance checks because the live player may be anywhere on the old map.
static class GeometryCheck
{
    static Vector3 Read(float[] v,int start=0)=>new(v[start],v[start+1],v[start+2]);

    public static void Inspect(Design design,Action<string> report)
    {
        var world=new Matrix4x4[design.parts.Length];
        int shown=0;
        for(int i=0;i<world.Length;i++) {
            var p=design.parts[i];
            if(shown<4 && (p.shape is "mesh" or "lathe" or "spell" || p.action=="burst" || p.target!="new")) {
                report("Checking "+p.label+" · "+(p.action=="burst"?"particles":p.shape));
                shown++;
            }
            if(p.shape is "spell" or "paint" or "remove") continue;
            if(p.shape=="mesh") {
                bool surface=false;
                for(int j=0;j<p.triangles.Length;j+=3) {
                    var a=Read(p.vertices,3*p.triangles[j]);
                    var b=Read(p.vertices,3*p.triangles[j+1]);
                    var c=Read(p.vertices,3*p.triangles[j+2]);
                    if(Vector3.Cross(b-a,c-a).LengthSquared()>0) {surface=true;break;}
                }
                if(!surface) throw new InvalidDataException(p.label+" needs a non-zero area triangle.");
            }
            if(p.shape=="lathe" && !Enumerable.Range(1,p.vertices.Length/2-1).Any(j=>{
                int k=2*j;
                return (p.vertices[k]>0 || p.vertices[k-2]>0) &&
                    (p.vertices[k]!=p.vertices[k-2] || p.vertices[k+1]!=p.vertices[k-1]);
            })) throw new InvalidDataException(p.label+" needs a profile with area.");
            if(p.target.StartsWith("prefab:",StringComparison.Ordinal)) continue;
            var size=Read(p.size);
            if(p.shape is "capsule" or "cylinder") size.Y*=.5f;
            var aRad=Read(p.rotation)*(MathF.PI/180);
            var local=Matrix4x4.CreateScale(size)*Matrix4x4.CreateFromYawPitchRoll(aRad.Y,aRad.X,aRad.Z)*
                Matrix4x4.CreateTranslation(Read(p.position));
            var m=world[i]=p.parent<0?local:local*world[p.parent];
            float scale=Vector3.TransformNormal(Vector3.UnitX,m).LengthSquared()+
                Vector3.TransformNormal(Vector3.UnitY,m).LengthSquared()+
                Vector3.TransformNormal(Vector3.UnitZ,m).LengthSquared();
            if(!(scale<=400*400 && m.Translation.LengthSquared()<=500*500))
                throw new InvalidDataException(p.label+" exceeds level bounds after inherited transforms. Use smaller local coordinates.");
        }
    }
}
