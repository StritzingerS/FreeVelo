using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace FreeVelo.EditorTools
{
    /// <summary>
    /// Command line builds (GitHub Actions, game-ci/unity-builder with buildMethod
    /// FreeVelo.EditorTools.FreeVeloBuild.BuildWindows). Reads -customBuildPath like game-ci's default builder.
    /// Also in the menu: FreeVelo → Build Windows app.
    /// </summary>
    public static class FreeVeloBuild
    {
        [MenuItem("FreeVelo/Build Windows app")]
        private static void BuildWindowsFromMenu()
        {
            string folder = EditorUtility.SaveFolderPanel("FreeVelo for Windows", "Builds", "Windows");
            if (string.IsNullOrEmpty(folder)) return;
            FreeVeloWindowsPlugins.UpdateIfChanged();
            Build(Path.Combine(folder, "FreeVelo.exe"));
            EditorUtility.RevealInFinder(folder);
        }

        public static void BuildWindows()
        {
            string path = Argument("-customBuildPath") ?? "Builds/Windows/FreeVelo.exe";
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) path = Path.Combine(path, "FreeVelo.exe");
            // The DLL CI just built stays (also in the pre-build step of BuildPlayer).
            Environment.SetEnvironmentVariable("FREEVELO_LOCAL_WINDOWS_PLUGIN", "1");
            if (!FreeVeloWindowsPlugins.UpdateIfChanged(keepLocal: true))
            {
                Debug.LogError("FreeVelo: FreeVeloBle.dll is missing");
                EditorApplication.Exit(1);
                return;
            }

            BuildReport report = Build(path);
            EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
        }

        private static BuildReport Build(string path)
        {
            // The plugin settings must be in place before the build collects its plugins.
            FreeVeloWindowsPlugins.Configure();
            FreeVeloWindowsPlugins.ConfigurePlayer();
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            var options = new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                locationPathName = path,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            };
            BuildReport report = BuildPipeline.BuildPlayer(options);
            Debug.Log($"FreeVelo: Windows build {report.summary.result}, {report.summary.totalSize / (1024 * 1024)} MB, {report.summary.totalErrors} errors → {path}");
            return report;
        }

        private static string Argument(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == name) return args[i + 1];
            }

            return null;
        }
    }
}
