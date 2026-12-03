// 批量改名工具 — 選擇資料夾
// 用 Windows 新式的資料夾選擇視窗（和檔案總管一樣有網址列、搜尋、左邊捷徑），可以按 Ctrl 一次選好幾個資料夾。
// 萬一新式視窗開不起來，就退回舊的資料夾樹狀視窗。
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

public static class FolderPicker
{
    // 傳回選到的資料夾；按取消傳回 null
    public static string[] Pick(IWin32Window owner, string title, bool multi = true)
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.OSVersion.Version.Major >= 6)
        {
            try { return PickModern(owner, title, multi); }
            catch { }   // 新式視窗有問題時，改用舊的
        }
        using (var d = new FolderBrowserDialog { Description = title })
            return d.ShowDialog(owner) == DialogResult.OK ? new[] { d.SelectedPath } : null;
    }

    const uint FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, FOS_ALLOWMULTISELECT = 0x200, FOS_PATHMUSTEXIST = 0x800;
    const uint SIGDN_FILESYSPATH = 0x80058000;
    const int ERROR_CANCELLED = unchecked((int)0x800704C7);
    // 固定的識別碼：Windows 會用它記住上次選的資料夾
    static Guid clientGuid = new Guid("5b6e3a51-6c0f-4f0e-9a64-2f1b7f3c2a11");

    static string[] PickModern(IWin32Window owner, string title, bool multi)
    {
        var dlg = (IFileOpenDialog)new FileOpenDialogCom();
        try
        {
            uint opts; dlg.GetOptions(out opts);
            opts |= FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST;
            if (multi) opts |= FOS_ALLOWMULTISELECT;
            dlg.SetOptions(opts);
            dlg.SetTitle(title);
            dlg.SetOkButtonLabel("加入資料夾");
            dlg.SetFileNameLabel("資料夾：");
            dlg.SetClientGuid(ref clientGuid);
            int hr = dlg.Show(owner != null ? owner.Handle : IntPtr.Zero);
            if (hr == ERROR_CANCELLED) return null;
            if (hr != 0) throw new COMException("資料夾視窗錯誤", hr);
            IShellItemArray arr; dlg.GetResults(out arr);
            var list = new List<string>();
            try
            {
                uint n; arr.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IShellItem it; arr.GetItemAt(i, out it);
                    try
                    {
                        IntPtr p; it.GetDisplayName(SIGDN_FILESYSPATH, out p);
                        try { var s = Marshal.PtrToStringUni(p); if (!string.IsNullOrEmpty(s)) list.Add(s); }
                        finally { Marshal.FreeCoTaskMem(p); }
                    }
                    finally { Marshal.ReleaseComObject(it); }
                }
            }
            finally { Marshal.ReleaseComObject(arr); }
            return list.Count > 0 ? list.ToArray() : null;
        }
        finally { Marshal.ReleaseComObject(dlg); }
    }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    class FileOpenDialogCom { }

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOpenDialog
    {
        [PreserveSig] int Show(IntPtr parent);
        void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(IntPtr pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        void GetFolder(out IShellItem ppsi);
        void GetCurrentSelection(out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItem ppsi);
        void AddPlace(IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
        void GetResults(out IShellItemArray ppenum);
        void GetSelectedItems(out IShellItemArray ppsai);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemArray
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
        void GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        void GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
        void GetAttributes(int attribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        void GetCount(out uint pdwNumItems);
        void GetItemAt(uint dwIndex, out IShellItem ppsi);
        void EnumItems(out IntPtr ppenumShellItems);
    }
}
