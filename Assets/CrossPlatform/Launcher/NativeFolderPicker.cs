using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Maimai.CrossPlatform.Launcher
{
    internal static class NativeFolderPicker
    {
#if UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)
        internal static bool Available => true;
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC)]
        private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)]
        private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr Send(IntPtr obj, IntPtr sel);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern void Set(IntPtr obj, IntPtr sel, byte value);
        internal static Task<string> Choose()
        {
            IntPtr panel = Send(objc_getClass("NSOpenPanel"), sel_registerName("openPanel"));
            Set(panel, sel_registerName("setCanChooseFiles:"), 0);
            Set(panel, sel_registerName("setCanChooseDirectories:"), 1);
            Set(panel, sel_registerName("setAllowsMultipleSelection:"), 0);
            if (Send(panel, sel_registerName("runModal")).ToInt64() != 1)
                return Task.FromResult<string>(null);
            IntPtr url = Send(panel, sel_registerName("URL"));
            return Task.FromResult(Marshal.PtrToStringUTF8(Send(url, sel_registerName("fileSystemRepresentation"))));
        }
#elif UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
        internal static bool Available => true;
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BrowseInfo
        {
            public IntPtr owner, root, displayName;
            public string title;
            public uint flags;
            public IntPtr callback, data;
            public int image;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHBrowseForFolderW(ref BrowseInfo info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SHGetPathFromIDListEx(IntPtr item, StringBuilder path, uint length, uint flags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();
        [DllImport("ole32.dll")]
        private static extern int OleInitialize(IntPtr reserved);
        [DllImport("ole32.dll")]
        private static extern void OleUninitialize();
        internal static Task<string> Choose()
        {
            IntPtr owner = GetActiveWindow();
            string result = null;
            var completion = new TaskCompletionSource<string>();
            var thread = new Thread(() =>
                                    {
                                        try
                                        {
                                            Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
                                            try
                                            {
                                                var info =
                                                    new BrowseInfo { owner = owner, title = "选择文件夹", flags = 0x51,
                                                                     displayName = Marshal.AllocHGlobal(520) };
                                                try
                                                {
                                                    var item = SHBrowseForFolderW(ref info);
                                                    if (item == IntPtr.Zero)
                                                        return;
                                                    try
                                                    {
                                                        var path = new StringBuilder(32768);
                                                        if (SHGetPathFromIDListEx(item, path, (uint)path.Capacity, 0))
                                                            result = path.ToString();
                                                    }
                                                    finally
                                                    {
                                                        Marshal.FreeCoTaskMem(item);
                                                    }
                                                }
                                                finally
                                                {
                                                    Marshal.FreeHGlobal(info.displayName);
                                                }
                                            }
                                            finally
                                            {
                                                OleUninitialize();
                                            }
                                        }
                                        catch (Exception e)
                                        {
                                            completion.TrySetException(e);
                                        }
                                        finally
                                        {
                                            completion.TrySetResult(result);
                                        }
                                    });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }
#else
        internal static bool Available => false;
        internal static Task<string> Choose() => Task.FromResult<string>(null);
#endif
    }
}
