using System;
using System.Runtime.InteropServices;

namespace LightPress
{
    // Use the Explorer folder picker so users can paste a path or use Quick Access.
    internal static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class OpenDialog { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("42F85136-DB7E-439C-85F1-E4075D135FC8")]
        interface FileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes();
            void SetFileTypeIndex();
            void GetFileTypeIndex();
            void Advise();
            void Unadvise();
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder();
            void SetFolder();
            void GetFolder();
            void GetCurrentSelection();
            void SetFileName();
            void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel();
            void SetFileNameLabel();
            void GetResult(out ShellItem item);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        interface ShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName(uint mode, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        }

        public static string Pick(IntPtr owner, string title = "选择扫描文件夹")
        {
            var dialog = (FileDialog)new OpenDialog();
            try
            {
                uint flags;
                dialog.GetOptions(out flags);
                dialog.SetOptions(flags | 0x20 | 0x40 | 0x800 | 0x2000000); // folders, filesystem, must exist, no recent
                dialog.SetTitle(title);
                int hr = dialog.Show(owner);
                if (hr == unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(hr);
                ShellItem item;
                dialog.GetResult(out item);
                try
                {
                    string result;
                    item.GetDisplayName(0x80058000, out result);
                    return result;
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
    }
}
