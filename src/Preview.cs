// 批量改名工具 — 檔案預覽
// 圖片、文字：程式自己讀進記憶體再顯示（不會鎖住檔案，改名不受影響）。
// 其他檔案（PDF、Word、Excel…）：用 Windows 檔案總管「預覽窗格」同一套預覽程式；沒有的話改顯示縮圖。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using ComIStream = System.Runtime.InteropServices.ComTypes.IStream;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;

public static class PreviewKinds
{
    static readonly HashSet<string> images = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".jpe", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico" };
    static readonly HashSet<string> texts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".txt", ".csv", ".log", ".xml", ".json", ".ini", ".md", ".html", ".htm" };
    public static bool IsImage(string ext) { return images.Contains(ext ?? ""); }
    public static bool IsText(string ext) { return texts.Contains(ext ?? ""); }
    public static bool IsWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

    // 給「預覽類型」清單用的說明
    public static string Describe(string ext)
    {
        if (IsImage(ext)) return "圖片";
        if (IsText(ext)) return "文字";
        if (IsWindows && ShellPreview.FindHandler(ext) != null) return "可預覽";
        return "只有縮圖";
    }

    // 讀圖片到記憶體（不鎖檔），照片會依拍攝方向轉正
    public static Image LoadImage(string path, out MemoryStream keep)
    {
        keep = null;
        byte[] bytes;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (fs.Length > 300L * 1024 * 1024) throw new IOException("圖片太大（超過 300MB）");
            bytes = new byte[fs.Length]; int got = 0;
            while (got < bytes.Length) { int n = fs.Read(bytes, got, bytes.Length - got); if (n <= 0) break; got += n; }
        }
        keep = new MemoryStream(bytes);
        var img = Image.FromStream(keep);
        try
        {
            foreach (int id in img.PropertyIdList)
            {
                if (id != 0x0112) continue;
                int o = img.GetPropertyItem(id).Value[0];
                var rf = o == 3 ? RotateFlipType.Rotate180FlipNone : o == 6 ? RotateFlipType.Rotate90FlipNone : o == 8 ? RotateFlipType.Rotate270FlipNone :
                         o == 2 ? RotateFlipType.RotateNoneFlipX : o == 4 ? RotateFlipType.RotateNoneFlipY : o == 5 ? RotateFlipType.Rotate90FlipX : o == 7 ? RotateFlipType.Rotate270FlipX : RotateFlipType.RotateNoneFlipNone;
                if (rf != RotateFlipType.RotateNoneFlipNone) img.RotateFlip(rf);
                break;
            }
        }
        catch { }
        return img;
    }

    public static string LoadText(string path)
    {
        byte[] bytes;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            int len = (int)Math.Min(fs.Length, 256 * 1024);
            bytes = new byte[len]; int got = 0;
            while (got < len) { int n = fs.Read(bytes, got, len - got); if (n <= 0) break; got += n; }
        }
        string text;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        else
        {
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch { try { text = Encoding.GetEncoding(950).GetString(bytes); } catch { text = Encoding.Default.GetString(bytes); } }   // 不是 UTF-8 就當 Big5（繁體中文 Windows 常見）
        }
        return text.Replace("\r\n", "\n").Replace("\n", "\r\n");
    }
}

// 預覽區：放在手動改名頁右邊
public class PreviewPane : Panel
{
    readonly PictureBox pic = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Visible = false };
    readonly TextBox txt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Visible = false, BorderStyle = BorderStyle.None };
    readonly Panel host = new Panel { Dock = DockStyle.Fill, Visible = false };
    readonly TLabel msg = new TLabel("", LabelRole.Dim) { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    MemoryStream keep;
    ShellPreview shell;
    public string CurrentPath { get; private set; }
    public event EventHandler UserClicked;   // 使用者自己點了預覽區
    public bool ShowingImage { get { return pic.Visible && pic.Image != null; } }

    public PreviewPane()
    {
        Controls.Add(pic); Controls.Add(txt); Controls.Add(host); Controls.Add(msg);
        host.Resize += (s, e) => { if (shell != null) shell.Resize(host.ClientRectangle); };
        MouseEventHandler clicked = (s, e) => { if (UserClicked != null) UserClicked(this, EventArgs.Empty); };
        pic.MouseDown += clicked; txt.MouseDown += clicked; msg.MouseDown += clicked; host.MouseDown += clicked;
        Message("在左邊選一個檔案，這裡就會顯示預覽。");
    }

    public void Message(string text)
    {
        Release();
        msg.Text = text; msg.Visible = true; msg.BringToFront();
        pic.Visible = txt.Visible = host.Visible = false;
    }

    // 放開目前預覽的檔案（改名前一定要呼叫，免得檔案被預覽程式鎖住）
    public void Release()
    {
        if (shell != null) { try { shell.Dispose(); } catch { } shell = null; }
        if (pic.Image != null) { var old = pic.Image; pic.Image = null; old.Dispose(); }
        if (keep != null) { keep.Dispose(); keep = null; }
        txt.Text = "";
        CurrentPath = null;
    }

    public void ShowFile(string path)
    {
        Release();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Message("找不到這個檔案（可能被移動、改名或刪除）。"); return; }
        string ext = Path.GetExtension(path);
        try
        {
            if (PreviewKinds.IsImage(ext))
            {
                pic.Image = PreviewKinds.LoadImage(path, out keep);
                pic.BackColor = Theme.Input;
                Show(pic);
            }
            else if (PreviewKinds.IsText(ext))
            {
                txt.Text = PreviewKinds.LoadText(path);
                txt.BackColor = Theme.Input; txt.ForeColor = Theme.Text; txt.Font = new Font("Consolas", UI.BaseFont.Size);
                Show(txt);
            }
            else if (PreviewKinds.IsWindows)
            {
                Show(host);
                host.BackColor = Color.White;
                shell = ShellPreview.TryOpen(path, host);
                if (shell == null)
                {
                    var thumb = ShellPreview.Thumbnail(path, Math.Max(host.Width, 512), Math.Max(host.Height, 512));
                    if (thumb != null) { pic.Image = thumb; pic.BackColor = Theme.Input; Show(pic); }
                    else { Message("這種檔案（" + ext + "）Windows 沒有提供預覽，可以按「用預設程式開啟」查看。"); return; }
                }
            }
            else { Message("這種檔案（" + ext + "）在這台電腦上沒辦法預覽。"); return; }
            CurrentPath = path;
        }
        catch (Exception ex) { Message("沒辦法預覽這個檔案：" + ex.Message); }
    }

    void Show(Control c)
    {
        msg.Visible = false;
        pic.Visible = c == pic; txt.Visible = c == txt; host.Visible = c == host;
        c.BringToFront();
    }

    protected override void Dispose(bool disposing) { if (disposing) Release(); base.Dispose(disposing); }
}

// 圖片彈出視窗：另外開一個視窗看大圖，左邊清單換檔案時會跟著換
public class ImageViewer : Form
{
    readonly Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
    readonly PictureBox pic = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
    readonly TLabel msg = new TLabel("", LabelRole.Dim) { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
    readonly TLabel bar = new TLabel("", LabelRole.Dim) { Dock = DockStyle.Bottom, AutoSize = false, Height = G.P(28), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(G.P(10), 0, 0, 0) };
    MemoryStream keep;
    bool actual;
    public event Action<int> Navigate;   // 在這個視窗按上下左右鍵，可以換清單裡的上一個／下一個檔案

    public ImageViewer()
    {
        Text = "圖片預覽"; KeyPreview = true; ShowInTaskbar = true;
        StartPosition = FormStartPosition.Manual;
        Font = UI.BaseFont;
        scroll.Controls.Add(pic);
        Controls.Add(scroll); Controls.Add(msg); Controls.Add(bar);
        pic.DoubleClick += (s, e) => { actual = !actual; Layout2(); };
        HandleCreated += (s, e) => Theme.StyleTitleBar(this);
        KeyDown += (s, e) => {
            if (e.KeyCode == Keys.Escape) { Close(); return; }
            int d = e.KeyCode == Keys.Down || e.KeyCode == Keys.Right || e.KeyCode == Keys.PageDown ? 1 : e.KeyCode == Keys.Up || e.KeyCode == Keys.Left || e.KeyCode == Keys.PageUp ? -1 : 0;
            if (d != 0 && Navigate != null) { Navigate(d); e.Handled = true; }
        };
        Recolor();
    }

    public void Recolor()
    {
        BackColor = Theme.Bg; scroll.BackColor = Theme.Bg; pic.BackColor = Theme.Bg;
        msg.BackColor = Theme.Bg; msg.ForeColor = Theme.TextDim; bar.BackColor = Theme.Header; bar.ForeColor = Theme.TextDim;
        if (IsHandleCreated) Theme.StyleTitleBar(this);
    }

    void Layout2()
    {
        if (pic.Image == null) return;
        if (actual) { pic.Dock = DockStyle.None; pic.SizeMode = PictureBoxSizeMode.AutoSize; pic.Location = Point.Empty; }
        else { pic.SizeMode = PictureBoxSizeMode.Zoom; pic.Dock = DockStyle.Fill; }
        bar.Text = "　" + Text.Replace("圖片預覽 — ", "") + "　　" + pic.Image.Width + " × " + pic.Image.Height + "　　點兩下：" + (actual ? "縮放到視窗大小" : "原始大小") + "　　↑↓：上一個／下一個檔案　　Esc：關閉";
    }

    public void ShowPath(string path)
    {
        Clear();
        string name = Path.GetFileName(path ?? "");
        Text = "圖片預覽 — " + name;
        if (string.IsNullOrEmpty(path) || !PreviewKinds.IsImage(Path.GetExtension(path)))
        {
            msg.Text = "目前選的「" + name + "」不是圖片。"; msg.Visible = true; msg.BringToFront(); bar.Text = ""; return;
        }
        try { pic.Image = PreviewKinds.LoadImage(path, out keep); msg.Visible = false; Layout2(); }
        catch (Exception ex) { msg.Text = "沒辦法開啟這張圖片：" + ex.Message; msg.Visible = true; msg.BringToFront(); }
    }

    public void Clear()
    {
        if (pic.Image != null) { var o = pic.Image; pic.Image = null; o.Dispose(); }
        if (keep != null) { keep.Dispose(); keep = null; }
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { Clear(); base.OnFormClosed(e); }
}

// ---------- Windows 預覽程式（和檔案總管預覽窗格同一套） ----------
public sealed class ShellPreview : IDisposable
{
    [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPreviewHandler
    {
        void SetWindow(IntPtr hwnd, ref RECT rect);
        void SetRect(ref RECT rect);
        void DoPreview();
        void Unload();
        void SetFocus();
        void QueryFocus(out IntPtr phwnd);
        [PreserveSig] uint TranslateAccelerator(IntPtr pmsg);
    }
    [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IInitializeWithFile { void Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, uint grfMode); }
    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IInitializeWithStream { void Initialize(ComIStream pstream, uint grfMode); }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm); }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

    [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint ctx, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    const string HandlerKey = @"shellex\{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    static readonly Dictionary<string, Guid?> cache = new Dictionary<string, Guid?>(StringComparer.OrdinalIgnoreCase);

    public static Guid? FindHandler(string ext)
    {
        if (string.IsNullOrEmpty(ext)) return null;
        Guid? found;
        if (cache.TryGetValue(ext, out found)) return found;
        found = null;
        try
        {
            var places = new List<string> { ext };
            using (var k = Registry.ClassesRoot.OpenSubKey(ext))
            {
                if (k != null)
                {
                    var prog = k.GetValue(null) as string; if (!string.IsNullOrEmpty(prog)) places.Add(prog);
                    var perceived = k.GetValue("PerceivedType") as string; if (!string.IsNullOrEmpty(perceived)) places.Add(@"SystemFileAssociations\" + perceived);
                }
            }
            using (var uc = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext + @"\UserChoice"))
            {
                var prog = uc != null ? uc.GetValue("ProgId") as string : null; if (!string.IsNullOrEmpty(prog)) places.Insert(1, prog);
            }
            places.Add(@"SystemFileAssociations\" + ext);
            foreach (var p in places)
            {
                using (var k = Registry.ClassesRoot.OpenSubKey(p + "\\" + HandlerKey))
                {
                    var v = k != null ? k.GetValue(null) as string : null;
                    Guid g;
                    if (!string.IsNullOrEmpty(v) && Guid.TryParse(v, out g)) { found = g; break; }
                }
            }
        }
        catch { }
        cache[ext] = found;
        return found;
    }

    IPreviewHandler handler;
    object obj;

    public static ShellPreview TryOpen(string path, Control host)
    {
        var clsid = FindHandler(Path.GetExtension(path));
        if (clsid == null) return null;
        var sp = new ShellPreview();
        try
        {
            Guid c = clsid.Value, iunk = new Guid("00000000-0000-0000-C000-000000000046");
            // 先試著在獨立的預覽程序裡開（和檔案總管一樣），預覽程式出問題也不會讓本程式當掉
            if (CoCreateInstance(ref c, IntPtr.Zero, 4 /*LOCAL_SERVER*/, ref iunk, out sp.obj) != 0 || sp.obj == null)
                if (CoCreateInstance(ref c, IntPtr.Zero, 1 /*INPROC_SERVER*/, ref iunk, out sp.obj) != 0 || sp.obj == null) return null;

            var ws = sp.obj as IInitializeWithStream;
            long size = new FileInfo(path).Length;
            if (ws != null && size < 200L * 1024 * 1024)
            {
                // 檔案先讀進記憶體再交給預覽程式：預覽中的檔案不會被鎖住，照樣可以改名
                byte[] bytes;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                { bytes = new byte[fs.Length]; int got = 0; while (got < bytes.Length) { int n = fs.Read(bytes, got, bytes.Length - got); if (n <= 0) break; got += n; } }
                ws.Initialize(new MemStream(bytes, Path.GetFileName(path)), 0);
            }
            else
            {
                var wf = sp.obj as IInitializeWithFile;
                if (wf == null) { sp.Dispose(); return null; }
                wf.Initialize(path, 0);
            }
            sp.handler = (IPreviewHandler)sp.obj;
            var r = ToRect(host.ClientRectangle);
            sp.handler.SetWindow(host.Handle, ref r);
            sp.handler.DoPreview();
            return sp;
        }
        catch { sp.Dispose(); return null; }
    }

    static RECT ToRect(Rectangle r) { return new RECT { left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom }; }

    public void Resize(Rectangle r)
    {
        if (handler == null) return;
        try { var rc = ToRect(r); handler.SetRect(ref rc); } catch { }
    }

    public void Dispose()
    {
        if (handler != null) { try { handler.Unload(); } catch { } handler = null; }
        if (obj != null) { try { Marshal.FinalReleaseComObject(obj); } catch { } obj = null; }
    }

    // 縮圖（沒有預覽程式時用）
    public static Image Thumbnail(string path, int w, int h)
    {
        IShellItemImageFactory f = null; IntPtr hbm = IntPtr.Zero;
        try
        {
            var iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out f);
            if (f.GetImage(new SIZE { cx = Math.Min(w, 1600), cy = Math.Min(h, 1600) }, 1 /*BIGGERSIZEOK*/, out hbm) != 0 || hbm == IntPtr.Zero) return null;
            return Image.FromHbitmap(hbm);
        }
        catch { return null; }
        finally
        {
            if (hbm != IntPtr.Zero) DeleteObject(hbm);
            if (f != null) { try { Marshal.ReleaseComObject(f); } catch { } }
        }
    }

    // 給預覽程式讀的記憶體資料流
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    sealed class MemStream : ComIStream
    {
        readonly byte[] data; readonly string name; long pos;
        public MemStream(byte[] d, string n) { data = d; name = n; }
        public void Read(byte[] pv, int cb, IntPtr pcbRead)
        {
            int n = (int)Math.Max(0, Math.Min(cb, data.Length - pos));
            if (n > 0) Array.Copy(data, pos, pv, 0, n);
            pos += n;
            if (pcbRead != IntPtr.Zero) Marshal.WriteInt32(pcbRead, n);
        }
        public void Write(byte[] pv, int cb, IntPtr pcbWritten) { throw new COMException("唯讀", unchecked((int)0x80030005)); }
        public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition)
        {
            long np = dwOrigin == 0 ? dlibMove : dwOrigin == 1 ? pos + dlibMove : data.Length + dlibMove;
            if (np < 0) throw new COMException("位置錯誤", unchecked((int)0x80030019));
            pos = np;
            if (plibNewPosition != IntPtr.Zero) Marshal.WriteInt64(plibNewPosition, pos);
        }
        public void SetSize(long libNewSize) { throw new COMException("唯讀", unchecked((int)0x80030005)); }
        public void CopyTo(ComIStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten)
        {
            int n = (int)Math.Max(0, Math.Min(cb, data.Length - pos));
            var buf = new byte[n]; Array.Copy(data, pos, buf, 0, n); pos += n;
            pstm.Write(buf, n, IntPtr.Zero);
            if (pcbRead != IntPtr.Zero) Marshal.WriteInt64(pcbRead, n);
            if (pcbWritten != IntPtr.Zero) Marshal.WriteInt64(pcbWritten, n);
        }
        public void Commit(int grfCommitFlags) { }
        public void Revert() { }
        public void LockRegion(long libOffset, long cb, int dwLockType) { throw new COMException("不支援", unchecked((int)0x80030001)); }
        public void UnlockRegion(long libOffset, long cb, int dwLockType) { throw new COMException("不支援", unchecked((int)0x80030001)); }
        public void Stat(out STATSTG pstatstg, int grfStatFlag)
        {
            pstatstg = new STATSTG { type = 2 /*STREAM*/, cbSize = data.Length, grfMode = 0 };
            if ((grfStatFlag & 1) == 0) pstatstg.pwcsName = name;   // 有些預覽程式要靠檔名判斷種類
        }
        public void Clone(out ComIStream ppstm) { var c = new MemStream(data, name); c.pos = pos; ppstm = c; }
    }
}
