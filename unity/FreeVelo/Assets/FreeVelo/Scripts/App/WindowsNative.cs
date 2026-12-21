#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace FreeVelo.App
{
    /// <summary>Small Win32 helpers for the Windows app: file dialogs, the Downloads folder, Explorer, staying awake.</summary>
    public static class WindowsNative
    {
        // ------------------------------------------------------------------ file dialogs (comdlg32)

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public string lpstrFilter;
            public IntPtr lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            public string lpstrInitialDir;
            public string lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public IntPtr lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        private const int OFN_OVERWRITEPROMPT = 0x00000002;
        private const int OFN_NOCHANGEDIR = 0x00000008;
        private const int OFN_ALLOWMULTISELECT = 0x00000200;
        private const int OFN_PATHMUSTEXIST = 0x00000800;
        private const int OFN_FILEMUSTEXIST = 0x00001000;
        private const int OFN_EXPLORER = 0x00080000;
        private const int BufferChars = 32 * 1024;

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetSaveFileNameW(ref OpenFileName ofn);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        /// <summary>
        /// Shows the "open" dialog; returns the chosen files (empty if cancelled).
        /// <paramref name="filter"/> like "Workouts|*.zwo;*.erg|All files|*.*".
        /// </summary>
        public static List<string> OpenFiles(string title, string filter, bool multiple)
        {
            var result = new List<string>();
            IntPtr buffer = Marshal.AllocHGlobal(BufferChars * 2);
            try
            {
                Marshal.WriteInt16(buffer, 0);
                var ofn = NewDialog(title, filter, buffer);
                ofn.Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | (multiple ? OFN_ALLOWMULTISELECT : 0);
                if (!GetOpenFileNameW(ref ofn)) return result;

                // One file: its full path. Several: the folder, then the names, each ended by \0, the list by \0\0.
                var parts = new List<string>();
                int offset = 0;
                while (offset < BufferChars)
                {
                    string part = Marshal.PtrToStringUni(IntPtr.Add(buffer, offset * 2));
                    if (string.IsNullOrEmpty(part)) break;
                    parts.Add(part);
                    offset += part.Length + 1;
                }

                if (parts.Count == 1) result.Add(parts[0]);
                for (int i = 1; i < parts.Count; i++) result.Add(Path.Combine(parts[0], parts[i]));
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>Shows the "save as" dialog; returns the chosen path or null.</summary>
        public static string SaveFile(string title, string suggestedName, string initialDir)
        {
            IntPtr buffer = Marshal.AllocHGlobal(BufferChars * 2);
            try
            {
                string name = suggestedName ?? string.Empty;
                if (name.Length >= BufferChars) name = name.Substring(0, BufferChars - 1);
                char[] chars = (name + "\0").ToCharArray();
                Marshal.Copy(chars, 0, buffer, chars.Length);
                string ext = Path.GetExtension(name).TrimStart('.');
                string filter = string.IsNullOrEmpty(ext) ? "All files|*.*" : $"*.{ext}|*.{ext}|All files|*.*";
                var ofn = NewDialog(title, filter, buffer);
                ofn.lpstrInitialDir = initialDir;
                ofn.lpstrDefExt = string.IsNullOrEmpty(ext) ? null : ext;
                ofn.Flags = OFN_EXPLORER | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;
                return GetSaveFileNameW(ref ofn) ? Marshal.PtrToStringUni(buffer) : null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static OpenFileName NewDialog(string title, string filter, IntPtr buffer) => new OpenFileName
        {
            lStructSize = Marshal.SizeOf(typeof(OpenFileName)),
            hwndOwner = GetActiveWindow(),
            lpstrFilter = filter.Replace('|', '\0') + "\0\0",
            nFilterIndex = 1,
            lpstrFile = buffer,
            nMaxFile = BufferChars,
            lpstrTitle = title,
        };

        // ------------------------------------------------------------------ folders and Explorer

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        private static readonly Guid DownloadsFolder = new Guid("374DE290-123F-4565-9164-39C4925E467B");

        /// <summary>The user's Downloads folder (wherever they moved it).</summary>
        public static string Downloads()
        {
            try
            {
                if (SHGetKnownFolderPath(DownloadsFolder, 0, IntPtr.Zero, out IntPtr path) == 0)
                {
                    string result = Marshal.PtrToStringUni(path);
                    Marshal.FreeCoTaskMem(path);
                    if (!string.IsNullOrEmpty(result)) return result;
                }
            }
            catch (Exception)
            {
            }

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        /// <summary>Opens an Explorer window with the file selected.</summary>
        public static void ShowInExplorer(string path)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
        }

        // ------------------------------------------------------------------ staying awake during a ride

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;
        private const uint ES_CONTINUOUS = 0x80000000;

        /// <summary>True: neither the screen nor the PC go to sleep (until false). Needs the Unity main thread.</summary>
        public static void KeepAwake(bool on)
        {
            try
            {
                SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
            }
            catch (Exception)
            {
            }
        }
    }
}
#endif
