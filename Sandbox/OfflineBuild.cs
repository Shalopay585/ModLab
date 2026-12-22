using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class OfflineBuild
{
    public static void Package()
    {
        var output = Environment.GetEnvironmentVariable("MODLAB_S1_BUILD");
        if (!Application.isBatchMode || !Path.IsPathRooted(output) || Directory.Exists(output))
            throw new InvalidOperationException("Use Build-SandboxPlayer.ps1 with a fresh target.");
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
            scenes = new[] { "Assets/ModLab/Bootstrap.unity", "Assets/Scenes/SampleScene.unity" },
            target = BuildTarget.StandaloneWindows64,
            locationPathName = Path.Combine(output, "ModLab.exe"),
            extraScriptingDefines = new[] { "MODLAB_S1" },
            options = BuildOptions.StrictMode
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new Exception("Offline build failed.");
        Debug.Log("MODLAB_S1_READY");
    }
}
