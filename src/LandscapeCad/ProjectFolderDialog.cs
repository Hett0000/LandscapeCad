using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CadPlugins.LandscapeCad
{
    // The .NET Framework FolderBrowserDialog uses a tree. Use the Shell's
    // folder mode so Explorer handles the address bar, search and UNC paths.
    internal static class ProjectFolderDialog
    {
        const uint PickFolders = 0x20, ForceFileSystem = 0x40, NoChangeDir = 8,
                   PathMustExist = 0x800, DontAddToRecent = 0x02000000;
        const uint FileSystemPath = 0x80058000;
        const int Cancelled = unchecked((int)0x800704C7);

        internal static string Choose(IntPtr panel, string previous,string title="打开工程文件夹")
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            IShellItem initial = null, selected = null;
            try
            {
                dialog.GetOptions(out var flags);
                dialog.SetOptions(flags | PickFolders | ForceFileSystem | NoChangeDir | PathMustExist | DontAddToRecent);
                dialog.SetTitle(title);
                dialog.SetOkButtonLabel("选择文件夹");
                if (Directory.Exists(previous))
                {
                    var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(previous, IntPtr.Zero, ref iid, out initial) >= 0)
                        dialog.SetFolder(initial);
                }

                // Use the current top-level host, including a floating CAD palette.
                int result = dialog.Show(panel == IntPtr.Zero ? GetActiveWindow() : GetAncestor(panel, 2));
                if (result == Cancelled) throw new OperationCanceledException();
                Marshal.ThrowExceptionForHR(result);
                dialog.GetResult(out selected);
                selected.GetDisplayName(FileSystemPath, out string folder);
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("无法访问工程文件夹 " + folder);
                return folder;
            }
            finally
            {
                if (selected != null) Marshal.ReleaseComObject(selected);
                if (initial != null) Marshal.ReleaseComObject(initial);
                Marshal.ReleaseComObject(dialog);
            }
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr window, uint flags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        // Keep methods in COM vtable order through GetResult and GetDisplayName.
        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint flags);
            void GetOptions(out uint flags);
            void SetDefaultFolder(IShellItem folder);
            void SetFolder(IShellItem folder);
            void GetFolder(out IShellItem folder);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        }
    }
}
