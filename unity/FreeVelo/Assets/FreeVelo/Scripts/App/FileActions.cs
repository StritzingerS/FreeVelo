using System;
using System.IO;
using UnityEngine;

namespace FreeVelo.App
{
    /// <summary>
    /// Share / save files (Android share sheet and Downloads; Windows: Explorer, Downloads and "save as" dialog;
    /// in the editor: show in Explorer).
    /// Both return a message for the user, including the reason when something fails.
    /// </summary>
    public static class FileActions
    {
        private const string FilesClass = "io.github.stritzingers.freevelo.files.UnityFiles";

        /// <summary>Opens the share sheet (e-mail, Drive, messenger, …).</summary>
        public static string Share(string path, string title)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "✗ " + L.Get("file_missing");
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                using (var files = new AndroidJavaClass(FilesClass))
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    files.CallStatic("share", player.GetStatic<AndroidJavaObject>("currentActivity"), path, title);
                }

                return null;
#elif UNITY_EDITOR
                UnityEditor.EditorUtility.RevealInFinder(path);
                return path;
#elif UNITY_STANDALONE_WIN
                WindowsNative.ShowInExplorer(path);
                return path;
#else
                return path;
#endif
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return Explain(e);
            }
        }

        /// <summary>Opens the share sheet with a text (e.g. the invite code); null on success, else a message.</summary>
        public static string ShareText(string text, string title)
        {
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                using (var intentClass = new AndroidJavaClass("android.content.Intent"))
                using (var intent = new AndroidJavaObject("android.content.Intent", "android.intent.action.SEND"))
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    intent.Call<AndroidJavaObject>("setType", "text/plain").Dispose();
                    intent.Call<AndroidJavaObject>("putExtra", "android.intent.extra.TEXT", text).Dispose();
                    using (var chooser = intentClass.CallStatic<AndroidJavaObject>("createChooser", intent, title))
                    {
                        activity.Call("startActivity", chooser);
                    }
                }
#elif !UNITY_EDITOR
                // No share sheet on the desktop: the text goes to the clipboard.
                GUIUtility.systemCopyBuffer = text;
#endif
                return null;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return Explain(e);
            }
        }

        /// <summary>Copies the file to Downloads/FreeVelo; returns a message for the user.</summary>
        public static string SaveToDownloads(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "✗ " + L.Get("file_missing");
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                using (var files = new AndroidJavaClass(FilesClass))
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    string saved = files.CallStatic<string>("saveToDownloads", player.GetStatic<AndroidJavaObject>("currentActivity"), path, Path.GetFileName(path));
                    if (!string.IsNullOrEmpty(saved) && !saved.StartsWith("!")) return "✓ " + saved;
                    // Writing to Downloads directly failed: the system's "save as" dialog instead.
                    Debug.LogWarning("Save to Downloads failed: " + (saved ?? "").TrimStart('!'));
                    return SaveAs(path) ?? L.Get("save_dialog");
                }
#elif UNITY_EDITOR
                UnityEditor.EditorUtility.RevealInFinder(path);
                return path;
#elif UNITY_STANDALONE_WIN
                string folder = Path.Combine(WindowsNative.Downloads(), "FreeVelo");
                Directory.CreateDirectory(folder);
                string target = Path.Combine(folder, Path.GetFileName(path));
                File.Copy(path, target, true);
                return "✓ " + target;
#else
                return path;
#endif
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return Explain(e);
            }
        }

        /// <summary>
        /// Opens the system "save as" dialog (the user picks the folder, Downloads by default; the app shows "✓ name"
        /// when copied). Null when the dialog opened, else a message.
        /// </summary>
        public static string SaveAs(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "✗ " + L.Get("file_missing");
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                using (var files = new AndroidJavaClass(FilesClass))
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    files.CallStatic("saveAs", player.GetStatic<AndroidJavaObject>("currentActivity"), path);
                }

                return null;
#elif UNITY_EDITOR
                UnityEditor.EditorUtility.RevealInFinder(path);
                return null;
#elif UNITY_STANDALONE_WIN
                string target = WindowsNative.SaveFile(null, Path.GetFileName(path), WindowsNative.Downloads());
                if (string.IsNullOrEmpty(target)) return null;
                File.Copy(path, target, true);
                return "✓ " + target;
#else
                return path;
#endif
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return Explain(e);
            }
        }

        private static string Explain(Exception e)
        {
            string text = e.Message ?? e.GetType().Name;
            // An outdated freevelo-ble.aar does not contain the file helpers yet.
            if (text.Contains("ClassNotFound") || text.Contains("UnityFiles") || text.Contains("NoSuchMethod"))
            {
                return "✗ " + L.Get("plugin_outdated");
            }

            return "✗ " + text;
        }
    }
}
