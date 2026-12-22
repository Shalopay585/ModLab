using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModLab.Editor
{
    public static class LabBuild
    {
        const string Boot = "Assets/ModLab/Bootstrap.unity";
        const string Level = "Assets/Scenes/SampleScene.unity";
        const string MaterialPath = "Assets/ModLab/Resources/LabSurface.mat";
        const string Description = "Assets/ModLab/Strafe.txt";
        const BuildTarget Target = BuildTarget.StandaloneWindows64;

        public static void Prepare()
        {
            if (!File.Exists(Boot))
            {
                if (!Application.isBatchMode) throw new InvalidOperationException("Use Tools/Build.ps1");
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                if (!EditorSceneManager.SaveScene(scene, Boot)) throw new IOException(Boot);
            }
            if (!AssetDatabase.IsValidFolder("Assets/ModLab/Resources"))
                AssetDatabase.CreateFolder("Assets/ModLab", "Resources");
            if (!File.Exists(MaterialPath))
                AssetDatabase.CreateAsset(new Material(Shader.Find("Universal Render Pipeline/Lit")), MaterialPath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(Boot,true), new EditorBuildSettingsScene(Level,true) };
            AssetDatabase.SaveAssets();
        }

        static string Hash(string path)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(path))).Replace("-", "");
        }

        public static void Package()
        {
            Prepare();
            string output = Environment.GetEnvironmentVariable("MODLAB_OUTPUT");
            if (!Path.IsPathRooted(output)) throw new ArgumentException("Set MODLAB_OUTPUT with Tools/Build.ps1");
            bool local = Environment.GetEnvironmentVariable("MODLAB_LOCAL") == "1";
            var fixture = Path.Combine(output, "Host/fixture");
            var host = Path.Combine(output, "Host/ModHost.exe");
            var runner = Path.Combine(output, "Runner/ModLabRunner.exe");
            if (!File.Exists(host) || !File.Exists(runner)) throw new FileNotFoundException("Run Tools/Prepare.ps1 first");
            var build = new AssetBundleBuild {
                assetBundleName = "strafe.bundle", assetNames = new[]{ Description }, addressableNames = new[]{ "description" }
            };
            if (BuildPipeline.BuildAssetBundles(fixture, new[] { build }, BuildAssetBundleOptions.ChunkBasedCompression, Target) == null)
                throw new IOException("Fixture bundle failed");
            var player = Path.Combine(output, local ? "Local" : "Client");
            Directory.CreateDirectory(player);
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes = new[] { Boot, Level }, target = Target,
                locationPathName = Path.Combine(player, "ModLab.exe"),
                options = BuildOptions.StrictMode | (local ? BuildOptions.Development : BuildOptions.None),
                extraScriptingDefines = local ? new[] { "MODLAB_LOCAL" } : Array.Empty<string>()
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new Exception("Build failed: " + report.summary.totalErrors + " errors");
            var data = Path.Combine(player, "ModLab_Data/StreamingAssets");
            Directory.CreateDirectory(data);
            File.Copy(runner, Path.Combine(data,"ModLabRunner.exe"),true);
            File.WriteAllLines(Path.Combine(data,"fixture.sha256"), new[] {
                Hash(Path.Combine(fixture,"strafe.bundle")), Hash(Path.Combine(fixture,"strafe.logic"))
            });
            if (local) File.WriteAllText(Path.Combine(data,"local-host.txt"),host);
            if (!local && File.Exists(Path.Combine(data,"local-host.txt"))) throw new Exception("Unexpected launcher metadata");
            Debug.Log("MODLAB_BUILD_OK " + report.summary.outputPath);
        }
    }
}
