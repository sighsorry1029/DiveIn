using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// Editor only. The plugin loads just the material (with its dependencies) and the disc.
public static class BuildUnderwater
{
    private const string Folder = "Assets/DiveIn/";
    private const string BundleName = "divein_underwater";

    public static void Run()
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        var apis = PlayerSettings.GetGraphicsAPIs(target);
        if (!apis.Contains(GraphicsDeviceType.Direct3D11) || !apis.Contains(GraphicsDeviceType.Vulkan))
            throw new InvalidOperationException("The project must build D3D11 and Vulkan shaders.");

        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(Folder + "Underwater.shader");
        if (!shader) throw new InvalidOperationException("Underwater.shader not imported.");
        if (ShaderUtil.ShaderHasError(shader))
            throw new InvalidOperationException(string.Join("\n", ShaderUtil.GetShaderMessages(shader)
                .Select(m => $"{m.file}:{m.line} {m.message}")));

        Texture2D slopes = BakeSlopes(out var focus);
        Texture2D particles = BakeParticleMasks();
        AssetDatabase.CreateAsset(slopes, Folder + "Slopes.asset");
        AssetDatabase.CreateAsset(focus, Folder + "Caustics.asset");
        AssetDatabase.CreateAsset(particles, Folder + "Particles.asset");
        Material material = new Material(shader);
        material.SetTexture("_Slopes", slopes);
        material.SetTexture("_Caustics", focus);
        material.SetTexture("_Particles", particles);
        AssetDatabase.CreateAsset(material, Folder + "Underwater.mat");
        AssetDatabase.CreateAsset(BakeDisc(), Folder + "Disc.asset");
        AssetDatabase.SaveAssets();

        Directory.CreateDirectory("Bundles");
        var build = new AssetBundleBuild {
            assetBundleName = BundleName,
            assetNames = new[] { Folder + "Underwater.mat", Folder + "Disc.asset" }
        };
        var result = BuildPipeline.BuildAssetBundles("Bundles", new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, target);
        if (!result || ShaderUtil.ShaderHasError(shader) || !result.GetAllAssetBundles().Contains(BundleName))
            throw new InvalidOperationException("Underwater bundle failed.");
        Debug.Log("DiveIn bundle ready: " + string.Join(", ", apis));
    }

    private static Texture2D BakeParticleMasks()
    {
        var args = Environment.GetCommandLineArgs();
        int input = Array.IndexOf(args, "-diveInTextures");
        if (input < 0 || input + 1 >= args.Length) throw new InvalidOperationException("Missing -diveInTextures");
        Texture2D Read(string name, int size)
        {
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp };
            if (!image.LoadImage(File.ReadAllBytes(Path.Combine(args[input + 1], name))) ||
                image.width != size || image.height != size)
                throw new InvalidDataException("Invalid particle source: " + name);
            return image;
        }

        // Only the two alpha masks enter the bundle; no source materials or prefabs.
        var mote = Read("DustMoteParticle.png", 256);
        var bubble = Read("bubble01.png", 64);
        const int n = 128;
        var masks = new Texture2D(n, n, TextureFormat.RGBA32, true, true) {
            filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp
        };
        // Two irregular groups of fine bubbles in the remaining channels.
        // Bake once, rather than drawing each tiny ring as its own quad.
        float[] Foam(int seed, int count)
        {
            var random = new System.Random(seed);
            float Next() => (float)random.NextDouble();
            var pixels = new float[n * n];
            for (int i = 0; i < count; i++)
            {
                float angle = Next() * Mathf.PI * 2;
                float radius = n * (0.06f + 0.33f * Next());
                float cx = n * 0.5f + radius * Mathf.Cos(angle);
                float cy = n * 0.5f + radius * Mathf.Sin(angle) * 0.72f;
                float size = 3f + 10f * Next() * Next();
                for (int y = (int)(cy - size); y <= cy + size; y++)
                for (int x = (int)(cx - size); x <= cx + size; x++)
                {
                    float u = (x + 0.5f - cx) / (2 * size) + 0.5f;
                    float v = (y + 0.5f - cy) / (2 * size) + 0.5f;
                    float alpha = bubble.GetPixelBilinear(u, v).a + 0.37f * mote.GetPixelBilinear(u, v).a;
                    pixels[y * n + x] = Mathf.Max(pixels[y * n + x], Mathf.Clamp01(alpha));
                }
            }
            return pixels;
        }
        var sparse = Foam(7741, 23);
        var dense = Foam(2148, 54);
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = (x + 0.5f) / n, v = (y + 0.5f) / n;
            masks.SetPixel(x, y, new Color(mote.GetPixelBilinear(u, v).a, bubble.GetPixelBilinear(u, v).a,
                sparse[y * n + x], dense[y * n + x]));
        }
        masks.Apply(true, false);
        UnityEngine.Object.DestroyImmediate(mote);
        UnityEngine.Object.DestroyImmediate(bubble);
        return masks;
    }

    private static Texture2D BakeSlopes(out Texture2D focus)
    {
        // Integer wave vectors make the height derivatives periodic on both axes.
        const int n = 512;
        var random = new System.Random(4573);
        var slope = new Vector2[n * n];
        focus = null;
        // Extend the existing spectrum to ~175 cycles per tile, below Nyquist.
        for (int wave = 0; wave < 93; wave++)
        {
            float a = (float)random.NextDouble() * 2f * Mathf.PI;
            float f = 2.5f * Mathf.Pow(2, wave / 15f);
            var k = new Vector2(Mathf.Round(Mathf.Cos(a) * f), Mathf.Round(Mathf.Sin(a) * f));
            var amplitude = k.normalized * (0.105f / Mathf.Pow(f, 0.17f));
            amplitude *= 1f - 0.65f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(68f, 176f, f));
            float phase = (float)random.NextDouble() * 2f * Mathf.PI;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                slope[y * n + x] += amplitude * Mathf.Sin((x * k.x + y * k.y) * (2f * Mathf.PI / n) + phase);
            // Keep the original 256² receiver and its ray offsets independent of surface detail.
            if (wave == 31)
            {
                const int size = 256;
                var low = new Vector2[size * size];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    low[y * size + x] = slope[(y * n + x) * (n / size)];
                focus = BakeCaustics(low, size);
            }
        }
        var map = new Texture2D(n, n, TextureFormat.RG16, true, true) {
            wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear
        };
        map.SetPixels(slope.Select(s => new Color(0.5f + s.x * 0.5f, 0.5f + s.y * 0.5f, 0f)).ToArray());
        map.Apply(true, false);
        return map;
    }

    private static Texture2D BakeCaustics(Vector2[] slope, int n)
    {
        // Splat a supersampled grid of refracted rays onto a periodic receiver.
        // Crossing rays build the bright, narrow folds. No ray tracing at runtime.
        const int samples = 4;
        var energy = new float[n * n];
        int At(int x, int y) => ((y + n) % n) * n + (x + n) % n;
        for (int j = 0; j < n * samples; ++j)
        for (int i = 0; i < n * samples; ++i)
        {
            int x = i / samples, y = j / samples;
            float u = i % samples / (float)samples, v = j % samples / (float)samples;
            var a = Vector2.Lerp(slope[At(x, y)], slope[At(x + 1, y)], u);
            var b = Vector2.Lerp(slope[At(x, y + 1)], slope[At(x + 1, y + 1)], u);
            Vector2 hit = new Vector2(x + u, y + v) + 29f * Vector2.Lerp(a, b, v);
            int ix = Mathf.FloorToInt(hit.x), iy = Mathf.FloorToInt(hit.y);
            float dx = hit.x - ix, dy = hit.y - iy;
            energy[At(ix, iy)] += (1 - dx) * (1 - dy);
            energy[At(ix + 1, iy)] += dx * (1 - dy);
            energy[At(ix, iy + 1)] += (1 - dx) * dy;
            energy[At(ix + 1, iy + 1)] += dx * dy;
        }
        var map = new Texture2D(n, n, TextureFormat.R8, true, true) {
            wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear
        };
        map.SetPixels(energy.Select(e => new Color(Mathf.Clamp01((e / (samples * samples) - 1f) * 0.27f), 0, 0)).ToArray());
        map.Apply(true, false);
        return map;
    }

    private static Mesh BakeDisc()
    {
        // Y is the fraction of camera-to-surface height. The last ring meets the horizon.
        // Sample the short waves close to the camera; far rings only carry long swells.
        const int segments = 96;
        float[] radii = {
            0.5f, 1, 1.5f, 2, 2.75f, 3.5f, 4.25f, 5, 5.75f, 6.5f, 7.25f, 8,
            8.75f, 9.5f, 10.25f, 11, 12, 13, 14, 15, 16, 17, 18, 20, 22,
            24, 26, 28, 30, 33, 36, 39, 42, 46, 50, 54, 58, 64, 72, 82,
            96, 112, 140, 180, 350
        };
        Vector3[] vertices = new Vector3[1 + segments * radii.Length];
        int[] indices = new int[segments * (2 * radii.Length - 1) * 3];
        vertices[0] = Vector3.up;
        int next = 0;
        for (int ring = 0; ring < radii.Length; ring++)
        {
            int start = 1 + ring * segments;
            for (int j = 0; j < segments; j++)
            {
                float a = j * (2f * Mathf.PI / segments);
                int i = start + j;
                int k = start + (j + 1) % segments;
                vertices[i] = new Vector3(Mathf.Cos(a) * radii[ring],
                    ring == radii.Length - 1 ? 0 : 1, Mathf.Sin(a) * radii[ring]);
                indices[next++] = ring == 0 ? 0 : i - segments;
                indices[next++] = i;
                indices[next++] = k;
                if (ring == 0) continue;
                indices[next++] = i - segments;
                indices[next++] = k;
                indices[next++] = k - segments;
            }
        }
        return new Mesh { name = "DiveIn.Disc", vertices = vertices, triangles = indices };
    }
}
