using System;
using System.IO;
using System.Net.Http;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace FreeVelo.EditorTools
{
    /// <summary>
    /// The Windows Bluetooth plugin (FreeVeloBle.dll from windows/ble, built by GitHub Actions, not stored in Git):
    /// - before every Windows build it compares the local file with the latest release on GitHub and downloads it
    ///   if it differs (CI puts the freshly built DLL there and builds with FreeVeloBuild.BuildWindows, which keeps it;
    ///   FREEVELO_LOCAL_WINDOWS_PLUGIN=1 does the same for builds from the menu),
    /// - menu FreeVelo → Update Windows plugin forces a download.
    /// The DLL is only included in Windows x64 players; the editor keeps using the simulated trainer.
    /// </summary>
    public static class FreeVeloWindowsPlugins
    {
        private const string Folder = "Assets/Plugins/x86_64";
        private const string FileName = "FreeVeloBle.dll";
        private const string Url = "https://github.com/StritzingerS/FreeVelo/releases/download/ble-windows-latest/FreeVeloBle.dll";

        private static string LocalPath => Folder + "/" + FileName;

        [MenuItem("FreeVelo/Update Windows plugin")]
        private static void ForceUpdate()
        {
            if (Download()) Configure();
        }

        /// <summary>
        /// Downloads the plugin if it is missing or differs from the latest release. Returns true if it is there.
        /// <paramref name="keepLocal"/>: a file that is already there is used as it is (CI builds it right before).
        /// </summary>
        public static bool UpdateIfChanged(bool keepLocal = false)
        {
            bool present = File.Exists(LocalPath);
            if (present && (keepLocal || Environment.GetEnvironmentVariable("FREEVELO_LOCAL_WINDOWS_PLUGIN") == "1")) return true;
            try
            {
                long remoteSize = RemoteSize();
                if (present && (remoteSize <= 0 || new FileInfo(LocalPath).Length == remoteSize)) return true; // offline: keep it
                return Download() || present;
            }
            catch (Exception e)
            {
                Debug.LogWarning("FreeVelo: could not check the Windows plugin version: " + e.Message);
                return present;
            }
        }

        private static long RemoteSize()
        {
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
            using (var request = new HttpRequestMessage(HttpMethod.Head, Url))
            using (var response = client.SendAsync(request).GetAwaiter().GetResult())
            {
                return response.IsSuccessStatusCode ? response.Content.Headers.ContentLength ?? -1 : -1;
            }
        }

        private static bool Download()
        {
            Directory.CreateDirectory(Folder);
            try
            {
                EditorUtility.DisplayProgressBar("FreeVelo", "Downloading " + FileName, 0.5f);
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) })
                {
                    byte[] bytes = client.GetByteArrayAsync(Url).GetAwaiter().GetResult();
                    File.WriteAllBytes(LocalPath, bytes);
                    Debug.Log($"FreeVelo: downloaded {FileName} ({bytes.Length / 1024} KB)");
                }

                AssetDatabase.Refresh();
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"FreeVelo: could not download {Url}: {e.Message}");
                return false;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>Windows x64 players only: not loaded by the editor (it would lock the file) nor other platforms.</summary>
        public static void Configure()
        {
            AssetDatabase.ImportAsset(LocalPath, ImportAssetOptions.ForceSynchronousImport);
            if (!(AssetImporter.GetAtPath(LocalPath) is PluginImporter importer)) return;
            bool changed = importer.GetCompatibleWithAnyPlatform() || importer.GetCompatibleWithEditor()
                || !importer.GetCompatibleWithPlatform(BuildTarget.StandaloneWindows64)
                || importer.GetCompatibleWithPlatform(BuildTarget.StandaloneLinux64)
                || importer.GetCompatibleWithPlatform(BuildTarget.StandaloneOSX);
            if (!changed) return;
            importer.SetCompatibleWithAnyPlatform(false);
            importer.SetCompatibleWithEditor(false);
            importer.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, true);
            importer.SetPlatformData(BuildTarget.StandaloneWindows64, "CPU", "x86_64");
            importer.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows, false);
            importer.SetCompatibleWithPlatform(BuildTarget.StandaloneLinux64, false);
            importer.SetCompatibleWithPlatform(BuildTarget.StandaloneOSX, false);
            importer.SaveAndReimport();
        }

        /// <summary>
        /// A normal window that can be resized (beside a video, say) and keeps running without the focus; Alt+Enter
        /// switches to full screen. The size at the first start: DesktopWindow.
        /// </summary>
        public static void ConfigurePlayer()
        {
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultIsNativeResolution = false;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.allowFullscreenSwitch = true;
            PlayerSettings.runInBackground = true;
        }

        private sealed class PreBuild : IPreprocessBuildWithReport
        {
            public int callbackOrder => 0;

            public void OnPreprocessBuild(BuildReport report)
            {
                if (report.summary.platform != BuildTarget.StandaloneWindows64) return;

                ConfigurePlayer();
                if (!UpdateIfChanged())
                {
                    throw new BuildFailedException("FreeVelo: FreeVeloBle.dll is missing – menu FreeVelo → Update Windows plugin.");
                }

                Configure();
            }
        }
    }
}
