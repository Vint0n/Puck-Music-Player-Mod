using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The Windows "Open" dialog, for choosing an image. It runs on its own thread so the game keeps drawing
    /// while it is open; the answer is picked up with <see cref="TryTakeResult"/>. Elsewhere, or if Windows
    /// refuses, <see cref="Open"/> returns false and the caller falls back to the Covers folder.
    /// </summary>
    internal static class FilePicker
    {
        private static readonly object gate = new object();
        private static bool open;
        private static bool done;
        private static string result;
        private static string failure;

        public static bool IsOpen
        {
            get
            {
                lock (gate)
                {
                    return open;
                }
            }
        }

        public static bool IsSupported => Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor;

        /// <summary>Opens the dialog. False if it can't be shown here, or one is already open.</summary>
        public static bool Open(string title)
        {
            if (!IsSupported)
            {
                return false;
            }
            IntPtr owner = IntPtr.Zero;
            try
            {
                owner = GetActiveWindow();
            }
            catch (Exception)
            {
                // No owner: the dialog still works, it just isn't tied to the game window.
            }
            lock (gate)
            {
                if (open)
                {
                    return false;
                }
                open = true;
                done = false;
                result = null;
                failure = null;
            }
            try
            {
                Thread thread = new Thread(() => Run(title, owner)) { IsBackground = true, Name = "Music player file picker" };
                try
                {
                    // The dialog's folder view needs a single-threaded apartment.
                    thread.SetApartmentState(ApartmentState.STA);
                }
                catch (Exception)
                {
                }
                thread.Start();
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not open the file picker: " + e.Message);
                lock (gate)
                {
                    open = false;
                }
                return false;
            }
        }

        /// <summary>
        /// True once the dialog has closed: <paramref name="path"/> is the chosen file, or null if it was cancelled
        /// or failed (then <paramref name="error"/> says why, or is null for a cancel).
        /// </summary>
        public static bool TryTakeResult(out string path, out string error)
        {
            lock (gate)
            {
                path = result;
                error = failure;
                if (!done)
                {
                    return false;
                }
                done = false;
                result = null;
                failure = null;
                return true;
            }
        }

        private static void Run(string title, IntPtr owner)
        {
            string chosen = null;
            string error = null;
            const int bufferChars = 1024;
            IntPtr buffer = Marshal.AllocHGlobal(bufferChars * 2);
            try
            {
                Marshal.Copy(new byte[bufferChars * 2], 0, buffer, bufferChars * 2);
                OpenFileName dialog = new OpenFileName
                {
                    structSize = Marshal.SizeOf(typeof(OpenFileName)),
                    owner = owner,
                    filter = "Images (*.png, *.jpg)\0*.png;*.jpg;*.jpeg\0\0",
                    file = buffer,
                    maxFile = bufferChars,
                    title = title,
                    flags = FileMustExist | PathMustExist | NoChangeDir | Explorer,
                };
                if (GetOpenFileName(ref dialog))
                {
                    chosen = Marshal.PtrToStringUni(buffer);
                }
                else
                {
                    int code = CommDlgExtendedError();
                    if (code != 0)
                    {
                        error = "Windows couldn't open the file picker (error " + code + ").";
                    }
                }
            }
            catch (Exception e)
            {
                error = "Couldn't open the file picker: " + e.Message;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            lock (gate)
            {
                result = string.IsNullOrEmpty(chosen) ? null : chosen;
                failure = error;
                done = true;
                open = false;
            }
        }

        private const int NoChangeDir = 0x8;
        private const int PathMustExist = 0x800;
        private const int FileMustExist = 0x1000;
        private const int Explorer = 0x80000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OpenFileName
        {
            public int structSize;
            public IntPtr owner;
            public IntPtr instance;
            public string filter;
            public IntPtr customFilter;
            public int maxCustomFilter;
            public int filterIndex;
            public IntPtr file;
            public int maxFile;
            public IntPtr fileTitle;
            public int maxFileTitle;
            public string initialDir;
            public string title;
            public int flags;
            public short fileOffset;
            public short fileExtension;
            public string defExt;
            public IntPtr custData;
            public IntPtr hook;
            public string templateName;
            public IntPtr reserved;
            public int reservedInt;
            public int flagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetOpenFileNameW", SetLastError = true)]
        private static extern bool GetOpenFileName(ref OpenFileName dialog);

        [DllImport("comdlg32.dll")]
        private static extern int CommDlgExtendedError();

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();
    }
}
