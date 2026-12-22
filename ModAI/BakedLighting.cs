using System;
using UnityEngine;

public sealed class BakedLighting
{
    readonly Vector3 origin, scale;
    readonly int nx, ny, nz;
    readonly Vector3[] coefficients;
    readonly float gain;
    public int ProbeCount => nx * ny * nz;

    BakedLighting(Bounds area, float spacing, float strength)
    {
        var size = area.size;
        origin = area.min;
        gain = Mathf.Clamp(strength, 0f, 6f);
        int Count(float width) => Mathf.Clamp(Mathf.CeilToInt(width / spacing), 1, 511) + 1;
        nx = Count(size.x);
        ny = Count(size.y);
        nz = Count(size.z);
        while (nx * ny * nz > 512)
        {
            if (nx >= ny && nx >= nz) nx--;
            else if (ny >= nz) ny--;
            else nz--;
        }
        scale = new Vector3((nx - 1) / size.x, (ny - 1) / size.y, (nz - 1) / size.z);
        coefficients = new Vector3[6 * ProbeCount];
    }

    public static BakedLighting Bake(ModLab.GameMod owner, Transform root, Bounds area,
        float spacing = 2f, int rays = 64, float gain = 1f)
    {
        if (!owner || !root || !root.IsChildOf(owner.transform) || !root.gameObject.activeInHierarchy)
            throw new ArgumentException("Bake an active owned subtree in Start.");
        var size = area.size;
        if (!(size.x > .01f && size.y > .01f && size.z > .01f && spacing > 0f) ||
            !float.IsFinite(size.sqrMagnitude + area.center.sqrMagnitude + gain + spacing))
            throw new ArgumentException("Use finite, positive probe bounds and spacing.");
        var field = new BakedLighting(area, Mathf.Max(.05f, spacing), gain);
        Physics.SyncTransforms();
        field.Capture(owner.transform, Mathf.Clamp(rays, 16, 128));
        field.Apply(owner, root, area);
        return field;
    }

    static Vector3 Rgb(Color c) => new Vector3(c.r, c.g, c.b);

    static Vector3 Albedo(Material material)
    {
        if (!material.HasProperty("_BaseColor")) return Vector3.one * .5f;
        var c = material.GetColor("_BaseColor");
        return Rgb(QualitySettings.activeColorSpace == ColorSpace.Linear ? c.linear : c);
    }

    static Vector3 Illuminate(Light light, Vector3 p, Vector3 n)
    {
        if (!light || !light.isActiveAndEnabled || light.intensity <= 0f) return Vector3.zero;
        bool directional = light.type == LightType.Directional;
        if (!directional && light.type != LightType.Point && light.type != LightType.Spot) return Vector3.zero;
        var delta = directional ? -light.transform.forward : light.transform.position - p;
        float distance = directional ? 150f : delta.magnitude;
        if (!directional && (distance < .01f || distance >= light.range)) return Vector3.zero;
        var dir = delta.normalized;
        float weight = Vector3.Dot(dir, n);
        if (weight <= 0f) return Vector3.zero;
        if (light.type == LightType.Spot)
        {
            float outer = Mathf.Cos(light.spotAngle * Mathf.Deg2Rad * .5f);
            float inner = Mathf.Cos(light.innerSpotAngle * Mathf.Deg2Rad * .5f);
            weight *= Mathf.Clamp01((Vector3.Dot(-dir, light.transform.forward) - outer) / Mathf.Max(.001f, inner - outer));
        }
        if (weight <= 0f || Physics.Raycast(p, dir, distance, ~0, QueryTriggerInteraction.Ignore)) return Vector3.zero;
        if (!directional) weight *= Mathf.Pow(1f - distance / light.range, 2f) / (1f + distance * distance);
        return Rgb(light.color.linear) * (weight * light.intensity * light.bounceIntensity);
    }

    int Index(int x, int y, int z) => 6 * (x + nx * (y + ny * z));

    void Capture(Transform owner, int samples)
    {
        var sun = RenderSettings.sun;
        var local = owner.GetComponentsInChildren<Light>();
        var directions = new Vector3[samples];
        for (int i = 0; i < samples; ++i)
        {
            float y = 1f - (i + .5f) * 2f / samples;
            float radius = Mathf.Sqrt(1f - y * y);
            directions[i] = new Vector3(radius * Mathf.Cos(i * 2.3999632f), y, radius * Mathf.Sin(i * 2.3999632f));
        }
        for (int z = 0; z < nz; z++)
        for (int y = 0; y < ny; y++)
        for (int x = 0; x < nx; x++)
        {
            int k = Index(x,y,z);
            var probe = origin + new Vector3(x / scale.x, y / scale.y, z / scale.z);
            foreach (var d in directions)
            {
                if (!Physics.Raycast(probe, d, out var hit, 80f, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (hit.rigidbody || !hit.collider.transform.IsChildOf(owner) ||
                    !hit.collider.TryGetComponent<MeshRenderer>(out var surface) || !surface.enabled) continue;
                Material material = surface.sharedMaterial;
                if (!material) continue;
                var p = hit.point + hit.normal * .025f;
                Vector3 incoming = Illuminate(sun, p, hit.normal);
                for (int i = 0; i < local.Length && i < 12; i++)
                    if (local[i] != sun) incoming += Illuminate(local[i], p, hit.normal);
                var bounce = Vector3.Scale(Albedo(material), incoming) / Mathf.PI;
                if (material.IsKeywordEnabled("_EMISSION") && material.HasProperty("_EmissionColor") &&
                    (!material.HasProperty("_EmissionMap") || !material.GetTexture("_EmissionMap")))
                    bounce += Rgb(material.GetColor("_EmissionColor"));
                bounce = Vector3.ClampMagnitude(bounce, 12f) * (4f * gain / samples);
                coefficients[k + (d.x > 0 ? 0 : 1)] += bounce * Mathf.Abs(d.x);
                coefficients[k + (d.y > 0 ? 2 : 3)] += bounce * Mathf.Abs(d.y);
                coefficients[k + (d.z > 0 ? 4 : 5)] += bounce * Mathf.Abs(d.z);
            }
        }
    }

    public Color Sample(Vector3 world, Vector3 normal)
    {
        var p = Vector3.Scale(world - origin, scale);
        p.x = Mathf.Clamp(p.x, 0, nx - 1);
        p.y = Mathf.Clamp(p.y, 0, ny - 1);
        p.z = Mathf.Clamp(p.z, 0, nz - 1);
        int x = Mathf.Min(nx - 2, (int)p.x), y = Mathf.Min(ny - 2, (int)p.y), z = Mathf.Min(nz - 2, (int)p.z);
        Vector3 f = p - new Vector3(x,y,z), c = Vector3.zero;
        var n = normal.normalized;
        for (int j = 0; j < 8; j++)
        {
            int a = j & 1, b = (j >> 1) & 1, d = j >> 2;
            int k = Index(x+a, y+b, z+d);
            float w = (a == 0 ? 1-f.x : f.x) * (b == 0 ? 1-f.y : f.y) * (d == 0 ? 1-f.z : f.z);
            c += w * (coefficients[k + (n.x > 0 ? 0 : 1)] * (n.x * n.x)
                + coefficients[k + (n.y > 0 ? 2 : 3)] * (n.y * n.y)
                + coefficients[k + (n.z > 0 ? 4 : 5)] * (n.z * n.z));
        }
        return new Color(c.x,c.y,c.z,1f);
    }

    void Apply(ModLab.GameMod owner, Transform root, Bounds area)
    {
        int remaining = 512;
        foreach (var mesh in root.GetComponentsInChildren<MeshRenderer>())
        {
            if (remaining == 0) break;
            Bounds box = mesh.bounds;
            if (!mesh.enabled || !area.Intersects(box) || mesh.GetComponentInParent<Rigidbody>()) continue;
            var materials = mesh.sharedMaterials;
            Vector3 average = Vector3.zero;
            for (int i = 0; i < 6; i++)
            {
                Vector3 axis = i < 2 ? Vector3.right : i < 4 ? Vector3.up : Vector3.forward;
                if ((i & 1) != 0) axis = -axis;
                var at = box.center + Vector3.Scale(axis,box.extents) + axis * .02f;
                average += Rgb(Sample(at, axis)) / 6f;
            }
            if (average.sqrMagnitude < 1e-8f) continue;
            bool edited = false;
            for (int i = 0; i < materials.Length && remaining > 0; i++)
            {
                var source = materials[i];
                if (!source || source.renderQueue >= 3000 || !source.HasProperty("_EmissionColor") ||
                    source.IsKeywordEnabled("_EMISSION")) continue;
                var value = Vector3.Scale(average, Albedo(source));
                var copy = owner.Own(new Material(source));
                copy.EnableKeyword("_EMISSION");
                if (copy.HasProperty("_EmissionMap")) copy.SetTexture("_EmissionMap", Texture2D.whiteTexture);
                copy.SetColor("_EmissionColor", new Color(value.x, value.y, value.z, 1f));
                materials[i] = copy;
                remaining--;
                edited = true;
            }
            if (edited) mesh.sharedMaterials = materials;
        }
    }
}
