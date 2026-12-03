// 批量改名工具 — 主視窗
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Xml.Serialization;

public partial class MainForm : Form
{
    static readonly string AppDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BatchRename");
    static readonly string SettingsPath = Path.Combine(AppDir, "settings.xml");
    static readonly string LogDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "批量改名紀錄");

    Settings cfg;
    readonly List<FileRow> rows = new List<FileRow>();
    readonly HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly List<string> undoLogs = new List<string>();     // 「上一步」：這次開啟後做過的改名
    Timer timer, saveTimer;
    bool filling, loading;
    UpdateInfo pendingUpdate;

    // 共用
    PillTabs tabs;
    readonly List<Control> pages = new List<Control>();
    Panel updateBar; TLabel lblUpdate; FlatBtn btnUpdate, btnSettings;
    InputBox tbTest; FlowLayoutPanel testParts; TLabel lblTestResult;

    // 改名頁
    Card gridCard;
    DataGridView grid; Chip chipTotal, chipReady, chipBad; FlatBtn btnRun, btnUndo; TLabel lblEmpty;
    // 範例學習頁
    InputBox tbFrom, tbTo; TLabel lblLearn; DataGridView learnGrid; Chip chipRules;
    // 名稱對照頁
    NiceList catList; DataGridView itemGrid; TLabel lblCatName, lblCatNote; FlatBtn btnNoteEdit, btnNoteDel;
    // 名單頁
    NiceList listList; DataGridView wordGrid; TLabel lblListName, lblListNote, lblListHint; Chip chipListKind;
    // 檔名格式頁
    NiceList fmtList; ScrollHost fmtEditor; InputBox tbFmtTpl; FlowLayoutPanel fmtCats, fmtDateFlow, fmtCustomDates, fmtPreview;
    TLabel lblFmtTitle, lblFmtCatsHint; TCheck cbFmtMonth; InputBox[] fmtDateBoxes; bool fmtLoading;
    // 外觀頁
    FlowLayoutPanel modeTiles, colorTiles; TLabel lblAboutVer;

    public MainForm(string[] args)
    {
        Updater.CleanupOld(Application.ExecutablePath);
        cfg = LoadSettings();
        Theme.Load(cfg);
        using (var g = CreateGraphics()) G.S = g.DpiX / 96f;
        UI.BaseFont = new Font("Microsoft JhengHei UI", 10f);
        Font = UI.BaseFont;
        Text = "批量改名工具 v" + Updater.CurrentText;
        Size = new Size(G.P(1240), G.P(860));
        MinimumSize = new Size(G.P(640), G.P(440));   // 可以縮得比較小；太小時內容會換行或出現捲軸
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true; KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        timer = new Timer { Interval = 300 };
        timer.Tick += (s, e) => { timer.Stop(); Safe(RefreshAll); };
        saveTimer = new Timer { Interval = 1500 };
        saveTimer.Tick += (s, e) => { saveTimer.Stop(); try { SaveSettings(cfg); } catch { } };

        loading = true;
        BuildUI();
        loading = false;
        EnableDrop(this);
        foreach (var p in pages) EnableDrop(p);
        UI.Apply(this);
        ApplyFonts(this);

        Perf.Context = () => {
            int n = 0; var st = new Stack<Control>(); st.Push(this);
            while (st.Count > 0) { var c = st.Pop(); n++; foreach (Control ch in c.Controls) st.Push(ch); }
            return "檔案 " + rows.Count + " 個、畫面元件 " + n + " 個、縮放 " + (int)(G.S * 100) + "%、視窗 " + Width + "×" + Height + "、" + Environment.OSVersion;
        };
        if (args != null && args.Length > 0) AddFiles(args);
        RefreshAll();
        HandleCreated += (s, e) => Theme.StyleTitleBar(this);
        Shown += (s, e) => { Theme.StyleTitleBar(this); UI.Apply(this); RestoreSplits(); grid.ClearSelection(); CheckUpdate(false); };
        ResizeEnd += (s, e) => Invalidate(true);
        FormClosing += (s, e) => { try { SaveSettings(cfg); } catch { } };
        KeyDown += (s, e) => {
            if (e.Control && e.KeyCode == Keys.Z && !(ActiveControl is TextBoxBase) && !(ActiveControl is InputBox) && !(ActiveControl is DataGridViewTextBoxEditingControl))
            {
                if (currentPage == PgManual) { if (mbtnUndo.Enabled) { e.Handled = true; Safe(ManualUndo); } }
                else if (btnUndo.Enabled) { e.Handled = true; Safe(UndoRename); }
            }
        };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (s, e) => {
            if (cfg.ThemeMode == "system" && Theme.SystemIsDark() != Theme.Dark) BeginInvoke(new Action(ApplyTheme));
        };
    }

    // ================= 小工具 =================
    static TLabel L(string t, LabelRole r = LabelRole.Text) { return new TLabel(t, r); }
    static FlatBtn B(string t, BtnKind k = BtnKind.Soft) { return new FlatBtn(t, k); }
    static FlowLayoutPanel Flow(bool rtl = false)
    {
        return new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, Margin = new Padding(0) };
    }
    static TableLayoutPanel Rows(params SizeType[] types)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = types.Length, Margin = new Padding(0), Padding = new Padding(0) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 欄寬跟著外框，不會撐出去
        foreach (var st in types) t.RowStyles.Add(st == SizeType.Percent ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        return t;
    }
    static TableLayoutPanel Cols(params float[] pct)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = pct.Length, RowCount = 1, Margin = new Padding(0), Padding = new Padding(0) };
        foreach (var p in pct) t.ColumnStyles.Add(p <= 0 ? new ColumnStyle(SizeType.AutoSize) : new ColumnStyle(SizeType.Percent, p));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return t;
    }
    // 卡片的標題列：左邊標題（＋小標籤），右邊按鈕
    static TableLayoutPanel CardHeader(Control[] left, Control[] right)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, G.P(6)) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var lf = Flow(); lf.WrapContents = false; lf.Controls.AddRange(left);
        var rf = Flow(true); rf.WrapContents = false; for (int i = right.Length - 1; i >= 0; i--) rf.Controls.Add(right[i]);
        t.Controls.Add(lf, 0, 0); t.Controls.Add(rf, 1, 0);
        return t;
    }
    static DataGridView NewGrid(bool editable)
    {
        var g = new DataGridView {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, Margin = new Padding(0),
        };
        if (!editable) g.ReadOnly = false;
        g.DataError += (s, e) => { e.ThrowException = false; };
        return g;
    }
    static DataGridViewTextBoxColumn TextCol(string name, string header, float weight, bool ro = true)
    {
        var c = new DataGridViewTextBoxColumn { Name = name, HeaderText = header, ReadOnly = ro, SortMode = DataGridViewColumnSortMode.NotSortable, MinimumWidth = G.P(70) };
        c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; c.FillWeight = weight;
        return c;
    }
    // 勾選欄：固定寬度，不跟著視窗變寬
    static DataGridViewCheckBoxColumn CheckCol(string name, string header, int width = 54)
    {
        var c = new DataGridViewCheckBoxColumn { Name = name, HeaderText = header, Resizable = DataGridViewTriState.False };
        c.AutoSizeMode = DataGridViewAutoSizeColumnMode.None; c.Width = G.P(width);
        return c;
    }

    // 可以拖拉的分隔區；拉過的位置會記住
    readonly List<Split> splits = new List<Split>();
    readonly Dictionary<Split, double> splitDefaults = new Dictionary<Split, double>();
    bool splitsReady;
    readonly Dictionary<Split, Func<int>> topPx = new Dictionary<Split, Func<int>>();
    // 上下分隔、上面區塊記住自己的高度（像素）；拉大視窗時多的空間給下面
    Split NewTopSplit(string key, Func<int> defaultHeight)
    {
        var sp = NewSplit(key, Orientation.Horizontal, 0);
        sp.FixedPanel = FixedPanel.Panel1;
        sp.SetMins(G.P(50), G.P(110));
        topPx[sp] = defaultHeight;
        return sp;
    }
    Split NewSplit(string key, Orientation o, double defaultRatio)
    {
        var sp = new Split(key, o);
        sp.SetMins(G.P(o == Orientation.Vertical ? 220 : 100), G.P(o == Orientation.Vertical ? 300 : 120));
        splits.Add(sp); splitDefaults[sp] = defaultRatio;
        sp.SplitterMoved += (s, e) => { if (splitsReady) SaveSplit(sp); };
        return sp;
    }
    static double LayoutValue(Settings c, string key)
    {
        foreach (var it in c.Layout ?? new List<string>())
        {
            int i = it.IndexOf('='); double v;
            if (i > 0 && it.Substring(0, i) == key && double.TryParse(it.Substring(i + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
        }
        return double.NaN;
    }
    void SetLayoutValue(string key, double v)
    {
        if (cfg.Layout == null) cfg.Layout = new List<string>();
        cfg.Layout.RemoveAll(x => x.StartsWith(key + "="));
        cfg.Layout.Add(key + "=" + v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
        saveTimer.Stop(); saveTimer.Start();
    }
    void SaveSplit(Split sp)
    {
        if (topPx.ContainsKey(sp)) SetLayoutValue(sp.Key, sp.SplitterDistance);
        else if (sp.Key == "main") SetLayoutValue("main", sp.Height - sp.SplitterDistance);           // 記住下方「試試看」的高度
        else { int total = sp.Orientation == Orientation.Vertical ? sp.Width : sp.Height; if (total > 0) SetLayoutValue(sp.Key, sp.SplitterDistance / (double)total); }
    }
    readonly HashSet<Split> restoredSplits = new HashSet<Split>();
    void RestoreSplits()
    {
        foreach (var sp in splits)
        {
            if (restoredSplits.Contains(sp) || sp.FindForm() == null || !sp.Visible) continue;
            int total = sp.Orientation == Orientation.Vertical ? sp.Width : sp.Height;
            if (total <= sp.Min1 + sp.Min2 + sp.SplitterWidth) continue;
            double v = LayoutValue(cfg, sp.Key);
            int d;
            if (topPx.ContainsKey(sp)) { int def = 0; try { def = topPx[sp](); } catch { } d = double.IsNaN(v) ? (def > 0 ? def : total / 3) : (int)v; }
            else if (sp.Key == "main") d = total - (int)(double.IsNaN(v) ? splitDefaults[sp] : v);
            else d = (int)(total * (double.IsNaN(v) ? splitDefaults[sp] : v));
            d = Math.Max(sp.Min1, Math.Min(total - sp.Min2 - sp.SplitterWidth, d));
            bool was = splitsReady; splitsReady = false;
            try { sp.SplitterDistance = d; } catch { }
            splitsReady = was;
            restoredSplits.Add(sp);
        }
        splitsReady = true;
    }
    void ApplyFonts(Control c)
    {
        var t = c as TLabel; if (t != null) t.ApplyFont(Font);
        foreach (Control ch in c.Controls) ApplyFonts(ch);
    }
    void Tip(Control c, string text) { new ToolTip().SetToolTip(c, text); }

    // ================= 拖曳檔案：整個視窗哪裡都可以放 =================
    readonly HashSet<Control> dropReady = new HashSet<Control>();
    void EnableDrop(Control c)
    {
        if (!dropReady.Add(c)) return;
        c.AllowDrop = true;
        c.DragEnter += OnDragOver; c.DragOver += OnDragOver;
        c.DragLeave += (s, e) => DropHighlight(false);
        c.DragDrop += OnDrop;
        foreach (Control ch in c.Controls) EnableDrop(ch);
        c.ControlAdded += (s, e) => EnableDrop(e.Control);
    }
    void OnDragOver(object s, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.Copy; DropHighlight(true); }
        else e.Effect = DragDropEffects.None;
    }
    void OnDrop(object s, DragEventArgs e)
    {
        DropHighlight(false);
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (files == null || files.Length == 0) return;
        Safe(() => {
            if (currentPage == PgManual) { AddManualFiles(files); return; }   // 在手動改名頁就加到手動改名清單
            if (currentPage != PgRename) ShowPage(PgRename);
            AddFiles(files); RefreshAll();
        });
    }
    bool dropOn;
    void DropHighlight(bool on)
    {
        if (on == dropOn || gridCard == null) return;
        dropOn = on;
        if (currentPage == PgManual) { ManualDropHighlight(on); return; }
        gridCard.AccentStrip = on;
        lblEmpty.Text = on ? "放開滑鼠，就會把檔案加入清單" : "把檔案或資料夾拖曳到這裡（拖到視窗任何地方都可以），或按上方「＋ 加入檔案」";
        lblEmpty.Visible = on || rows.Count == 0;
        if (on) lblEmpty.BringToFront();
        gridCard.Invalidate(true);
    }

    // ================= 整體版面 =================
    void BuildUI()
    {
        var root = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent);
        Controls.Add(root);

        // 頂部：標題、分頁、主題切換
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Tag = "header", Padding = new Padding(G.P(16), G.P(10), G.P(16), G.P(10)), Margin = new Padding(0) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var brand = Flow(); brand.WrapContents = false;
        brand.Controls.Add(new TLabel("✦", LabelRole.Accent) { Margin = new Padding(0, G.P(4), G.P(4), 0) });
        brand.Controls.Add(L("批量改名工具", LabelRole.Title));
        brand.Controls.Add(new Chip("v" + Updater.CurrentText, ChipKind.Accent));
        tabs = new PillTabs { Margin = new Padding(G.P(24), 0, 0, 0), Font = UI.BaseFont };
        tabs.Items.AddRange(new[] { "改名", "手動改名", "範例學習", "名稱對照", "名單", "檔名格式" });
        tabs.Size = tabs.GetPreferredSize(Size.Empty);
        btnSettings = B("⚙ 設定", BtnKind.Ghost);
        Tip(btnSettings, "外觀（亮色／暗色、主題色）和更新");
        btnSettings.Click += (s, e) => Safe(() => ShowPage(SettingsPage));
        header.Controls.Add(brand, 0, 0); header.Controls.Add(tabs, 1, 0); header.Controls.Add(btnSettings, 2, 0);
        // 視窗拉窄時先把左上的標題藏起來，讓分頁按鈕永遠看得到
        header.Resize += (s, e) => {
            int need = header.Padding.Horizontal + brand.PreferredSize.Width + tabs.Width + tabs.Margin.Horizontal + btnSettings.Width + btnSettings.Margin.Horizontal + G.P(8);
            bool show = header.Width >= need;
            if (brand.Visible != show) brand.Visible = show;
        };
        root.Controls.Add(header, 0, 0);

        root.Controls.Add(BuildUpdateBar(), 0, 1);

        var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(G.P(10), G.P(8), G.P(10), 0), Margin = new Padding(0) };
        host.Resize += (s, e) => host.Invalidate(true);
        pages.Add(BuildRenamePage()); pages.Add(BuildManualPage()); pages.Add(BuildLearnPage()); pages.Add(BuildMapPage());
        pages.Add(BuildListsPage()); pages.Add(BuildFormatPage()); pages.Add(BuildSettingsPage());
        foreach (var p in pages) { p.Dock = DockStyle.Fill; p.Visible = p == pages[0]; host.Controls.Add(p); }
        pageHost = host; currentPage = 0;
        tabs.SelectedIndexChanged += (s, e) => { if (!syncingTabs) Safe(() => ShowPage(tabs.SelectedIndex)); };
        var mainSplit = NewSplit("main", Orientation.Horizontal, G.P(150));
        mainSplit.FixedPanel = FixedPanel.Panel2;          // 拉大視窗時，多出來的空間給上面的內容
        mainSplit.SetMins(G.P(200), G.P(70));
        mainSplit.Panel1.Controls.Add(host);
        mainSplit.Panel2.Controls.Add(BuildTestPanel());
        root.Controls.Add(mainSplit, 0, 2);
    }

    // 切換分頁：只把正在看的那一頁放在畫面上，切過去時再依目前的視窗大小重新排版
    // （隱藏的頁面不會在背景重算版面，避免切回來時版面破碎）
    Panel pageHost;
    readonly Dictionary<Control, int> pageGen = new Dictionary<Control, int>();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    void Redraw(Control c, bool on)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT || !c.IsHandleCreated) return;
        try { SendMessage(c.Handle, 0x000B, (IntPtr)(on ? 1 : 0), IntPtr.Zero); } catch { }   // WM_SETREDRAW：換頁時先停止重畫，換好再一次畫出來
    }
    int currentPage; bool syncingTabs;
    const int PgRename = 0, PgManual = 1, PgLearn = 2, PgMap = 3, PgList = 4, PgFormat = 5, SettingsPage = 6;
    static readonly string[] PageNames = { "改名", "手動改名", "範例學習", "名稱對照", "名單", "檔名格式", "設定" };
    void ShowPage(int i)
    {
        if (i < 0 || i >= pages.Count || i == currentPage) return;
        var page = pages[i];
        // 設定頁不屬於上面的分頁：分頁列取消選取，設定按鈕亮起來
        syncingTabs = true;
        try
        {
            if (i == SettingsPage) { if (tabs.SelectedIndex != -1) tabs.SelectedIndex = -1; }
            else if (tabs.SelectedIndex != i) tabs.SelectedIndex = i;
        }
        finally { syncingTabs = false; }
        btnSettings.Kind = i == SettingsPage ? BtnKind.Soft : BtnKind.Ghost; btnSettings.Invalidate();
        using (Perf.Begin("切換到「" + PageNames[i] + "」"))
        {
            Redraw(pageHost, false);
            try
            {
                // 所有分頁一直放在畫面裡，只是切換顯示：不用重新排版整頁（Windows 上重新排版很慢）
                page.Visible = true; page.BringToFront();
                for (int k = 0; k < pages.Count; k++) if (k != i) pages[k].Visible = false;
                currentPage = i;
                Perf.Mark("顯示");
                int g;
                if (!pageGen.TryGetValue(page, out g) || g != Theme.Gen) { UI.Apply(page); pageGen[page] = Theme.Gen; Perf.Mark("上色"); }
                RestoreSplits();
                if (i == PgFormat) ShowFormat();
                if (i == PgList) ShowList();
                if (i == PgMap) ShowCategory();
                if (i == PgRename && rowsStale) RefreshAll();
                if (i == PgManual) SchedulePreview();
                Perf.Mark("內容");
            }
            finally { Redraw(pageHost, true); pageHost.Invalidate(true); }
        }
    }

    // ---------- 更新提示列 ----------
    Control BuildUpdateBar()
    {
        updateBar = new Panel { Dock = DockStyle.Fill, AutoSize = true, Visible = false, Tag = "soft", Padding = new Padding(G.P(16), G.P(4), G.P(16), G.P(4)), Margin = new Padding(0) };
        var f = Flow(); f.WrapContents = false;
        lblUpdate = L("", LabelRole.Accent);
        btnUpdate = B("立即更新", BtnKind.Primary);
        var later = B("稍後再說", BtnKind.Ghost);
        f.Controls.AddRange(new Control[] { lblUpdate, btnUpdate, later });
        updateBar.Controls.Add(f);
        btnUpdate.Click += (s, e) => DoUpdate();
        later.Click += (s, e) => updateBar.Visible = false;
        return updateBar;
    }

    // ---------- 下方「試試看」 ----------
    Control BuildTestPanel()
    {
        var wrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(G.P(10), 0, G.P(10), G.P(10)), Margin = new Padding(0) };
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(G.P(16), G.P(10), G.P(8), G.P(10)) };
        var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = new Padding(0), Padding = new Padding(0, 0, G.P(8), 0) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tbTest = new InputBox("115.09月高空工作車(日)檢查表(甲公司)") { Placeholder = "輸入任何檔名，或在「改名」頁點一下某個檔案" };
        testParts = Flow(); testParts.WrapContents = true;
        lblTestResult = L("", LabelRole.Success);
        lblTestResult.Font = new Font(UI.BaseFont.FontFamily, 11f, FontStyle.Bold);
        t.Controls.Add(new TLabel("試試看", LabelRole.Dim) { Margin = new Padding(0, G.P(10), G.P(10), 0) }, 0, 0); t.Controls.Add(tbTest, 1, 0);
        t.Controls.Add(new TLabel("辨識出", LabelRole.Dim) { Margin = new Padding(0, G.P(9), G.P(10), 0) }, 0, 1); t.Controls.Add(testParts, 1, 1);
        t.Controls.Add(new TLabel("新檔名", LabelRole.Dim) { Margin = new Padding(0, G.P(6), G.P(10), 0) }, 0, 2); t.Controls.Add(lblTestResult, 1, 2);
        card.Controls.Add(new ScrollHost(t)); wrap.Controls.Add(card);
        tbTest.Box.TextChanged += (s, e) => Safe(UpdateTest);
        return wrap;
    }

    void UpdateTest()
    {
        if (tbTest == null || loading) return;
        var p = Core.Process(tbTest.Text.Trim(), cfg, Core.BuildMap(cfg));
        testParts.SuspendLayout();
        testParts.Controls.Clear();
        if (p.Ok)
        {
            if (p.Category.Length > 0) testParts.Controls.Add(new Chip("分類 " + p.Category, ChipKind.Info));
            foreach (var kv in p.Parts)
                if (kv.Key != "廠商" && kv.Value.Length > 0) testParts.Controls.Add(new Chip(kv.Key + " " + kv.Value, ChipKind.Neutral));
            testParts.Controls.Add(new Chip(p.UsedRule != null ? "套用學到的規則" : "格式：" + p.Format.Name, ChipKind.Accent));
            lblTestResult.Text = p.Final; lblTestResult.Role = LabelRole.Success;
        }
        else { lblTestResult.Text = "無法辨識：" + p.Error; lblTestResult.Role = LabelRole.Danger; }
        if (p.RuleErrors.Count > 0) testParts.Controls.Add(new Chip("⚠ " + string.Join("；", p.RuleErrors.ToArray()), ChipKind.Warning));
        foreach (Control c in testParts.Controls) { c.Font = Font; c.BackColor = Theme.Card; }
        lblTestResult.ForeColor = lblTestResult.RoleColor();
        testParts.ResumeLayout();
    }

    // ================= 分頁 1：改名 =================
    Control BuildRenamePage()
    {
        var page = Rows(SizeType.Percent, SizeType.AutoSize);

        var top = new Card { Dock = DockStyle.Fill };
        var topRows = Rows(SizeType.AutoSize, SizeType.AutoSize); topRows.AutoSize = true;
        chipTotal = new Chip("共 0 個"); chipReady = new Chip("將改名 0 個", ChipKind.Success); chipBad = new Chip("有問題 0 個", ChipKind.Danger);
        var bAdd = B("＋ 加入檔案", BtnKind.Primary); var bDir = B("加入資料夾", BtnKind.Outline); bDir.KeepColor = true;
        var bImport = B("匯入資料夾", BtnKind.Outline); bImport.KeepColor = true;
        Tip(bImport, "清單換成只有指定資料夾裡的檔案（原本清單裡的會先移除）");
        Tip(bDir, "把資料夾裡的檔案加進目前的清單（原本的保留）");
        topRows.Controls.Add(CardHeader(new Control[] { L("檔案清單", LabelRole.Title), chipTotal, chipReady, chipBad }, new Control[] { bImport, bDir, bAdd }), 0, 0);
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left = Flow();
        var bAll = B("全部勾選", BtnKind.Ghost); var bNone = B("全部取消", BtnKind.Ghost); var bRemove = B("移除選取", BtnKind.Ghost);
        var bClear = B("清空清單", BtnKind.Ghost); var bReset = B("恢復自動命名", BtnKind.Ghost); var bLearn = B("把手動改的學起來", BtnKind.Ghost);
        Tip(bReset, "選取的檔案如果手動改過新檔名，改回程式自動產生的名稱");
        Tip(bLearn, "在「新檔名」欄點兩下改成你要的樣子，再按這裡，程式就會學起來");
        left.Controls.AddRange(new Control[] { bAll, bNone, bRemove, bClear, bReset, bLearn });
        btnUndo = B("↶ 上一步", BtnKind.Outline); btnUndo.Enabled = false;
        Tip(btnUndo, "復原剛才的「執行改名」（Ctrl+Z）");
        bar.Controls.Add(left, 0, 0); bar.Controls.Add(btnUndo, 1, 0);
        topRows.Controls.Add(bar, 0, 1);
        var topHost = new ScrollHost(topRows);
        top.Controls.Add(topHost);
        var renameSplit = NewTopSplit("renameTop", () => topRows.GetPreferredSize(new Size(Math.Max(G.P(200), top.Width - top.Padding.Horizontal), 0)).Height + top.Padding.Vertical + G.P(4));
        renameSplit.Panel1.Controls.Add(top);
        page.Controls.Add(renameSplit, 0, 0);

        gridCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(G.P(8), G.P(6), G.P(8), G.P(8)) };
        grid = NewGrid(true); grid.AllowDrop = true;
        grid.CellFormatting += GridCellColors;
        grid.Columns.Add(CheckCol("Apply", "改"));
        grid.Columns.Add(TextCol("Old", "原檔名", 37));
        grid.Columns.Add(TextCol("New", "新檔名（點兩下可直接修改）", 37, false));
        grid.Columns.Add(TextCol("Status", "狀態", 21));
        lblEmpty = new TLabel("把檔案或資料夾拖曳到這裡（拖到視窗任何地方都可以），或按上方「＋ 加入檔案」", LabelRole.Dim) { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        gridCard.Controls.Add(grid); gridCard.Controls.Add(lblEmpty); lblEmpty.BringToFront();
        renameSplit.Panel2.Controls.Add(gridCard);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(G.P(6), G.P(2), G.P(6), 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var bl = Flow();
        var bOld = B("恢復以前的改名…", BtnKind.Ghost); var bLog = B("改名紀錄資料夾", BtnKind.Ghost);
        bl.Controls.AddRange(new Control[] { bOld, bLog });
        btnRun = B("執行改名  →", BtnKind.Primary);
        btnRun.Font = new Font(UI.BaseFont.FontFamily, 11f, FontStyle.Bold);
        bottom.Controls.Add(bl, 0, 0); bottom.Controls.Add(btnRun, 1, 0);
        page.Controls.Add(bottom, 0, 1);

        // 事件
        bAdd.Click += (s, e) => {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "選擇要改名的檔案（可按 Ctrl 或 Shift 多選）", Filter = "所有檔案 (*.*)|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) Safe(() => { AddFiles(d.FileNames); RefreshAll(); });
        };
        bDir.Click += (s, e) => {
            var dirs = FolderPicker.Pick(this, "選擇資料夾（可以按 Ctrl 多選；會加入資料夾裡的所有檔案，不含子資料夾）");
            if (dirs != null) Safe(() => { AddFiles(dirs); RefreshAll(); });
        };
        bImport.Click += (s, e) => {
            var dirs = FolderPicker.Pick(this, "匯入資料夾（清單會換成只有這個資料夾裡的檔案，不含子資料夾）", false);
            if (dirs == null) return;
            Safe(() => {
                int changed = rows.Count(r => r.Manual);
                if (changed > 0 && !UI.Confirm(this, "匯入資料夾", "清單裡有 " + changed + " 個手動修改過、還沒改名的檔案，匯入後會從清單移除（檔案本身不受影響）。要繼續嗎？", "匯入", "取消")) return;
                rows.Clear(); paths.Clear();
                AddFiles(dirs); RefreshAll();
            });
        };
        bRemove.Click += (s, e) => {
            foreach (DataGridViewRow gr in grid.SelectedRows) { var r = (FileRow)gr.Tag; rows.Remove(r); paths.Remove(r.Path); }
            RefreshAll();
        };
        bClear.Click += (s, e) => {
            if (rows.Count > 0 && !UI.Confirm(this, "清空清單", "要把清單裡的 " + rows.Count + " 個檔案都移除嗎？（只是從清單移除，不會刪除檔案）", "清空", "取消")) return;
            rows.Clear(); paths.Clear(); FillGrid();
        };
        bAll.Click += (s, e) => { foreach (var r in rows) r.Excluded = false; FillGrid(); };
        bNone.Click += (s, e) => { foreach (var r in rows) r.Excluded = true; FillGrid(); };
        bReset.Click += (s, e) => { foreach (DataGridViewRow gr in grid.SelectedRows) ((FileRow)gr.Tag).Manual = false; RefreshAll(); };
        bLearn.Click += (s, e) => Safe(LearnFromManual);
        btnUndo.Click += (s, e) => Safe(UndoRename);
        btnRun.Click += (s, e) => Safe(RunRename);
        bOld.Click += (s, e) => Safe(RunUndoFromFile);
        bLog.Click += (s, e) => Safe(() => { Directory.CreateDirectory(LogDir); System.Diagnostics.Process.Start("explorer.exe", "\"" + LogDir + "\""); });


        grid.CurrentCellDirtyStateChanged += (s, e) => {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellContentClick += (s, e) => { if (e.RowIndex >= 0 && grid.Columns[e.ColumnIndex].Name == "Apply") grid.EndEdit(); };
        grid.CellValueChanged += (s, e) => {
            if (filling || e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != "Apply") return;
            var gr = grid.Rows[e.RowIndex]; var r = (FileRow)gr.Tag;
            bool v = gr.Cells["Apply"].Value is bool && (bool)gr.Cells["Apply"].Value;
            r.Excluded = !v;
            if (v && !r.Ok) RequestRefresh(); else UpdateCount();
        };
        grid.CellEndEdit += (s, e) => {
            if (grid.Columns[e.ColumnIndex].Name != "New") return;
            var gr = grid.Rows[e.RowIndex]; var r = (FileRow)gr.Tag;
            string txt = Convert.ToString(gr.Cells["New"].Value).Trim();
            if (r.Ext.Length > 0 && txt.EndsWith(r.Ext, StringComparison.OrdinalIgnoreCase)) txt = txt.Substring(0, txt.Length - r.Ext.Length);
            if (txt != r.NewStem) { r.NewStem = txt; r.Manual = true; }
            RequestRefresh();
        };
        grid.SelectionChanged += (s, e) => {
            if (filling || grid.CurrentRow == null || grid.CurrentRow.Tag == null) return;
            tbTest.Text = ((FileRow)grid.CurrentRow.Tag).Stem;
        };
        return page;
    }

    // ================= 分頁 2：範例學習 =================
    Control BuildLearnPage()
    {
        TableLayoutPanel trRef = null; Card teachRef = null;
        var page = NewTopSplit("learnTop", () => trRef.GetPreferredSize(new Size(Math.Max(G.P(200), teachRef.Width - teachRef.Padding.Horizontal - G.P(20)), 0)).Height + teachRef.Padding.Vertical + G.P(6));

        var teach = new Card { Dock = DockStyle.Fill, AccentStrip = true, Padding = new Padding(G.P(16), G.P(12), G.P(6), G.P(12)) };
        var tr = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize); tr.AutoSize = true; tr.AutoSizeMode = AutoSizeMode.GrowAndShrink; tr.Padding = new Padding(0, 0, G.P(10), 0);
        tr.Controls.Add(L("教程式一個新的改法", LabelRole.Title), 0, 0);
        tr.Controls.Add(new TLabel("遇到改得不對的檔名，輸入「原檔名」和「想要的結果」，按「學起來」。程式會自己找出規律，以後同一種文件都照這樣改。\r\n" +
                                   "如果和以前學過的規則重複或衝突，程式會先問你，不會直接蓋掉。", LabelRole.Dim) { MaximumSize = new Size(G.P(1100), 0) }, 0, 1);
        var inp = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, G.P(6), 0, 0) };
        inp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); inp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); inp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tbFrom = new InputBox() { Placeholder = "例如：甲公司-移動式起重機查驗表1150320(KEF-6390)" };
        tbTo = new InputBox() { Placeholder = "例如：甲公司-移動式起重機查驗表115年3月20-(KEF-6390)" };
        var bFill = B("帶入「試試看」的檔名", BtnKind.Ghost); var bLearn = B("學起來", BtnKind.Primary);
        inp.Controls.Add(L("原檔名") , 0, 0); inp.Controls.Add(tbFrom, 1, 0); inp.Controls.Add(bFill, 2, 0);
        inp.Controls.Add(L("想要的結果"), 0, 1); inp.Controls.Add(tbTo, 1, 1); inp.Controls.Add(bLearn, 2, 1);
        foreach (Control c in inp.Controls) if (c is TLabel) c.Margin = new Padding(0, G.P(10), G.P(10), 0);
        tr.Controls.Add(inp, 0, 2);
        lblLearn = L(""); lblLearn.MaximumSize = new Size(G.P(1100), 0);
        tr.Controls.Add(lblLearn, 0, 3);
        teach.Controls.Add(new ScrollHost(tr));
        page.Panel1.Controls.Add(teach);
        trRef = tr; teachRef = teach;

        var list = new Card { Dock = DockStyle.Fill };
        var lr = Rows(SizeType.AutoSize, SizeType.Percent);
        chipRules = new Chip("0 條");
        var bEdit = B("編輯", BtnKind.Soft); var bDel = B("刪除", BtnKind.Danger);
        lr.Controls.Add(CardHeader(new Control[] { L("已學會的規則", LabelRole.Title), chipRules, L("點兩下可以編輯，取消勾選＝暫停使用", LabelRole.Dim) }, new Control[] { bEdit, bDel }), 0, 0);
        learnGrid = NewGrid(true);
        learnGrid.MultiSelect = false;
        learnGrid.Columns.Add(CheckCol("Enabled", "使用"));
        learnGrid.Columns.Add(TextCol("Doc", "文件", 13));
        learnGrid.Columns.Add(TextCol("Case", "適用情況", 16));
        learnGrid.Columns.Add(TextCol("Tpl", "新檔名的樣子", 31));
        learnGrid.Columns.Add(TextCol("From", "範例：原檔名", 17));
        learnGrid.Columns.Add(TextCol("To", "範例：結果", 17));
        lr.Controls.Add(learnGrid, 0, 1);
        list.Controls.Add(lr);
        page.Panel2.Controls.Add(list);
        FillLearnGrid();


        bFill.Click += (s, e) => { tbFrom.Text = tbTest.Text.Trim(); tbTo.Box.Focus(); };
        bLearn.Click += (s, e) => Safe(() => { LearnOne(tbFrom.Text, tbTo.Text, true); });
        learnGrid.CurrentCellDirtyStateChanged += (s, e) => {
            if (learnGrid.IsCurrentCellDirty && learnGrid.CurrentCell is DataGridViewCheckBoxCell) learnGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        learnGrid.CellContentClick += (s, e) => { if (e.RowIndex >= 0 && learnGrid.Columns[e.ColumnIndex].Name == "Enabled") learnGrid.EndEdit(); };
        learnGrid.CellValueChanged += (s, e) => {
            if (loading || e.RowIndex < 0 || learnGrid.Columns[e.ColumnIndex].Name != "Enabled") return;
            Safe(() => CheckEnableOverlap(learnGrid.Rows[e.RowIndex]));
            Changed();
        };
        learnGrid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && learnGrid.Columns[e.ColumnIndex].Name != "Enabled") Safe(() => EditRule((Learned)learnGrid.Rows[e.RowIndex].Tag)); };
        bEdit.Click += (s, e) => {
            if (learnGrid.CurrentRow == null) { UI.Info(this, "編輯規則", "請先在清單點一下要編輯的規則。"); return; }
            Safe(() => EditRule((Learned)learnGrid.CurrentRow.Tag));
        };
        bDel.Click += (s, e) => {
            if (learnGrid.CurrentRow == null) return;
            var l = (Learned)learnGrid.CurrentRow.Tag;
            if (!UI.Confirm(this, "刪除規則", "要刪除這條規則嗎？\r\n\r\n文件：" + l.DocKey + "\r\n情況：" + Core.DescribeSignature(l.Signature) +
                            "\r\n樣子：" + Core.FriendlyTemplate(l.Template), "刪除", "取消")) return;
            cfg.LearnedRules.Remove(l); FillLearnGrid(); Changed();
        };
        return page;
    }

    void RecolorLearnGrid()
    {
        UI.StyleGrid(learnGrid);
        foreach (DataGridViewRow r in learnGrid.Rows) { var l = r.Tag as Learned; r.DefaultCellStyle.ForeColor = l != null && !l.Enabled ? Theme.TextDim : Color.Empty; }
    }
    void FillLearnGrid()
    {
        bool was = loading; loading = true;
        Learned cur = learnGrid.CurrentRow != null ? learnGrid.CurrentRow.Tag as Learned : null;
        learnGrid.Rows.Clear();
        foreach (var l in cfg.LearnedRules)
        {
            int i = learnGrid.Rows.Add(l.Enabled, l.DocKey, Core.DescribeSignature(l.Signature) + (l.ExactOnly && !Core.IsAnyCase(l.Signature) ? "（只用這種）" : ""), Core.FriendlyTemplate(l.Template), l.ExampleFrom, l.ExampleTo);
            learnGrid.Rows[i].Tag = l;
            if (!l.Enabled) learnGrid.Rows[i].DefaultCellStyle.ForeColor = Theme.TextDim;
            if (l == cur) learnGrid.CurrentCell = learnGrid.Rows[i].Cells["Doc"];
        }
        chipRules.Text = cfg.LearnedRules.Count + " 條";
        UI.StyleGrid(learnGrid);
        loading = was;
    }

    // ================= 分頁 3：名稱對照（分類） =================
    Control BuildMapPage()
    {
        var page = NewSplit("map", Orientation.Vertical, 0.32);

        var left = new Card { Dock = DockStyle.Fill };
        var lr = Rows(SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
        var bAddCat = B("＋ 新增分類", BtnKind.Primary);
        lr.Controls.Add(CardHeader(new Control[] { L("分類", LabelRole.Title) }, new Control[] { bAddCat }), 0, 0);
        catList = new NiceList { Font = UI.BaseFont };
        catList.TitleOf = o => ((Category)o).Name;
        catList.SubOf = o => ((Category)o).Note;
        catList.BadgeOf = o => ((Category)o).Items.Count + " 項";
        lr.Controls.Add(catList, 0, 1);
        var lb = Flow();
        var bEditCat = B("編輯", BtnKind.Soft); var bDelCat = B("刪除", BtnKind.Danger);
        var bUp = B("↑", BtnKind.Ghost); var bDown = B("↓", BtnKind.Ghost);
        Tip(bUp, "往上移"); Tip(bDown, "往下移");
        lb.Controls.AddRange(new Control[] { bEditCat, bDelCat, bUp, bDown });
        lr.Controls.Add(lb, 0, 2);
        left.Controls.Add(lr);
        page.Panel1.Controls.Add(left);

        var right = new Card { Dock = DockStyle.Fill, AccentStrip = true };
        var rr = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
        lblCatName = L("", LabelRole.Title);
        btnNoteEdit = B("＋ 新增註解", BtnKind.Ghost); btnNoteDel = B("刪除註解", BtnKind.Ghost);
        rr.Controls.Add(CardHeader(new Control[] { lblCatName }, new Control[] { btnNoteEdit, btnNoteDel }), 0, 0);
        lblCatNote = L("", LabelRole.Dim); lblCatNote.MaximumSize = new Size(G.P(760), 0);
        rr.Controls.Add(lblCatNote, 0, 1);
        var ib = Flow();
        var bAddItem = B("＋ 新增項目", BtnKind.Primary); var bEditItem = B("編輯", BtnKind.Soft); var bDelItem = B("刪除", BtnKind.Danger); var bMove = B("移到其他分類…", BtnKind.Ghost);
        ib.Controls.AddRange(new Control[] { bAddItem, bEditItem, bDelItem, bMove });
        rr.Controls.Add(ib, 0, 2);
        itemGrid = NewGrid(true);
        itemGrid.Columns.Add(TextCol("From", "原本的名稱（檔名裡的寫法）", 50, false));
        itemGrid.Columns.Add(TextCol("To", "改成（留空＝不換名，只歸類）", 50, false));
        rr.Controls.Add(itemGrid, 0, 3);
        rr.Controls.Add(new TLabel("辨識出的文件名稱和「原本的名稱」完全一樣時，就換成「改成」的寫法。項目也決定文件屬於哪個分類，「檔名格式」可以指定給分類。表格裡點兩下也能直接修改。", LabelRole.Dim) { MaximumSize = new Size(G.P(780), 0) }, 0, 4);
        right.Controls.Add(rr);
        page.Panel2.Controls.Add(right);

        FillCatList(0);
        catList.SelectedIndexChanged += (s, e) => ShowCategory();
        catList.DoubleClick += (s, e) => EditCategory();
        bAddCat.Click += (s, e) => Safe(() => {
            var v = UI.Prompt(this, "新增分類", "例如「檢查表」「作業申請」。註解可以不填，有填才會顯示。", new[] { "分類名稱", "註解" }, new[] { "", "" },
                              new[] { false, true }, vals => ValidateCatName(vals[0], null));
            if (v == null) return;
            cfg.Categories.Add(new Category { Name = v[0], Note = v[1] });
            FillCatList(cfg.Categories.Count - 1); Changed();
        });
        bEditCat.Click += (s, e) => Safe(EditCategory);
        bDelCat.Click += (s, e) => Safe(() => {
            var c = CurCat(); if (c == null) return;
            if (!UI.Confirm(this, "刪除分類", "要刪除「" + c.Name + "」和裡面的 " + c.Items.Count + " 個項目嗎？" +
                            (FormatsUsing(c.Name).Count > 0 ? "\r\n指定給這個分類的格式會改回預設格式。" : ""), "刪除", "取消")) return;
            foreach (var f in cfg.Formats) f.Categories.Remove(c.Name);
            int i = cfg.Categories.IndexOf(c); cfg.Categories.Remove(c);
            FillCatList(Math.Min(i, cfg.Categories.Count - 1)); Changed();
        });
        EventHandler move = (s, e) => {
            var c = CurCat(); if (c == null) return;
            int i = cfg.Categories.IndexOf(c), j = i + (s == bUp ? -1 : 1);
            if (j < 0 || j >= cfg.Categories.Count) return;
            cfg.Categories[i] = cfg.Categories[j]; cfg.Categories[j] = c;
            FillCatList(j); Changed();
        };
        bUp.Click += move; bDown.Click += move;
        btnNoteEdit.Click += (s, e) => Safe(() => {
            var c = CurCat(); if (c == null) return;
            var v = UI.Prompt(this, c.Note.Length > 0 ? "編輯註解" : "新增註解", "「" + c.Name + "」的說明，會顯示在分類名稱下面。", new[] { "註解" }, new[] { c.Note }, new[] { true });
            if (v == null) return;
            c.Note = v[0]; FillCatList(cfg.Categories.IndexOf(c)); Changed();
        });
        btnNoteDel.Click += (s, e) => {
            var c = CurCat(); if (c == null || c.Note.Length == 0) return;
            if (!UI.Confirm(this, "刪除註解", "要刪除「" + c.Name + "」的註解嗎？", "刪除", "取消")) return;
            c.Note = ""; FillCatList(cfg.Categories.IndexOf(c)); Changed();
        };
        bAddItem.Click += (s, e) => Safe(() => {
            var c = CurCat(); if (c == null) { UI.Info(this, "新增項目", "請先新增或選一個分類。"); return; }
            var v = UI.Prompt(this, "新增項目到「" + c.Name + "」", "「原本的名稱」是檔名裡的寫法，例如「高空車檢查表」；「改成」留空表示不換名、只歸到這個分類。",
                              new[] { "原本的名稱", "改成" }, new[] { "", "" }, null, vals => ValidateItem(vals[0], null));
            if (v == null) return;
            c.Items.Add(new MapItem { From = v[0], To = v[1] });
            ShowCategory(); FillCatList(cfg.Categories.IndexOf(c)); Changed();
        });
        bEditItem.Click += (s, e) => Safe(EditItem);
        itemGrid.CellDoubleClick += (s, e) => { };   // 雙擊直接進入編輯（表格本身支援）
        bDelItem.Click += (s, e) => {
            var c = CurCat(); if (c == null || itemGrid.SelectedRows.Count == 0) return;
            var del = new List<MapItem>(); foreach (DataGridViewRow gr in itemGrid.SelectedRows) del.Add((MapItem)gr.Tag);
            if (!UI.Confirm(this, "刪除項目", "要刪除選取的 " + del.Count + " 個項目嗎？", "刪除", "取消")) return;
            foreach (var it in del) c.Items.Remove(it);
            ShowCategory(); FillCatList(cfg.Categories.IndexOf(c)); Changed();
        };
        bMove.Click += (s, e) => Safe(() => {
            var c = CurCat(); if (c == null || itemGrid.SelectedRows.Count == 0) return;
            var others = cfg.Categories.Where(x => x != c).ToList();
            if (others.Count == 0) { UI.Info(this, "移到其他分類", "目前只有一個分類。"); return; }
            int ch = UI.Choose(this, "移到其他分類", "要把選取的項目移到哪個分類？", others.Select(x => x.Name).Concat(new[] { "取消" }).ToArray());
            if (ch < 0 || ch >= others.Count) return;
            foreach (DataGridViewRow gr in itemGrid.SelectedRows) { var it = (MapItem)gr.Tag; c.Items.Remove(it); others[ch].Items.Add(it); }
            ShowCategory(); FillCatList(cfg.Categories.IndexOf(c)); Changed();
        });
        itemGrid.CellEndEdit += (s, e) => {
            var gr = itemGrid.Rows[e.RowIndex]; var it = (MapItem)gr.Tag; if (it == null) return;
            string v = Convert.ToString(gr.Cells[e.ColumnIndex].Value ?? "").Trim();
            if (itemGrid.Columns[e.ColumnIndex].Name == "From")
            {
                string err = ValidateItem(v, it);
                if (err != null) { UI.Info(this, "名稱對照", err); gr.Cells["From"].Value = it.From; return; }
                it.From = v;
            }
            else it.To = v;
            Changed();
        };
        return page;
    }

    Category CurCat() { return catList.SelectedItem as Category; }

    void FillCatList(int select)
    {
        catList.BeginUpdate(); catList.Items.Clear();
        foreach (var c in cfg.Categories) catList.Items.Add(c);
        catList.EndUpdate();
        if (cfg.Categories.Count > 0) catList.SelectedIndex = Math.Max(0, Math.Min(select, cfg.Categories.Count - 1));
        ShowCategory();
    }

    void ShowCategory()
    {
        var c = CurCat();
        lblCatName.Text = c == null ? "（還沒有分類，按左邊「＋ 新增分類」）" : c.Name;
        lblCatNote.Text = c == null ? "" : c.Note;
        lblCatNote.Visible = c != null && c.Note.Length > 0;
        btnNoteEdit.Text = c != null && c.Note.Length > 0 ? "編輯註解" : "＋ 新增註解";
        btnNoteEdit.Visible = c != null; btnNoteDel.Visible = c != null && c.Note.Length > 0;
        btnNoteEdit.Size = btnNoteEdit.GetPreferredSize(Size.Empty);
        itemGrid.Rows.Clear();
        if (c != null)
            foreach (var it in c.Items) { int i = itemGrid.Rows.Add(it.From, it.To); itemGrid.Rows[i].Tag = it; }
        UI.StyleGrid(itemGrid);
    }

    void EditCategory()
    {
        var c = CurCat(); if (c == null) return;
        var v = UI.Prompt(this, "編輯分類", "註解可以留空，留空就不會顯示。", new[] { "分類名稱", "註解" }, new[] { c.Name, c.Note },
                          new[] { false, true }, vals => ValidateCatName(vals[0], c));
        if (v == null) return;
        if (v[0] != c.Name) foreach (var f in cfg.Formats) { int k = f.Categories.IndexOf(c.Name); if (k >= 0) f.Categories[k] = v[0]; }
        c.Name = v[0]; c.Note = v[1];
        FillCatList(cfg.Categories.IndexOf(c)); Changed();
    }

    void EditItem()
    {
        var c = CurCat(); if (c == null || itemGrid.CurrentRow == null) return;
        var it = (MapItem)itemGrid.CurrentRow.Tag;
        var v = UI.Prompt(this, "編輯項目", "「改成」留空表示不換名、只歸到這個分類。", new[] { "原本的名稱", "改成" }, new[] { it.From, it.To }, null, vals => ValidateItem(vals[0], it));
        if (v == null) return;
        it.From = v[0]; it.To = v[1];
        ShowCategory(); Changed();
    }

    string ValidateCatName(string name, Category self)
    {
        if (name.Length == 0) return "分類名稱不能是空的。";
        foreach (var c in cfg.Categories) if (c != self && c.Name == name) return "已經有一個叫「" + name + "」的分類了。";
        return null;
    }

    string ValidateItem(string from, MapItem self)
    {
        if (from.Length == 0) return "「原本的名稱」不能是空的。";
        foreach (var c in cfg.Categories)
            foreach (var it in c.Items)
                if (it != self && it.From == from) return "「" + from + "」已經在「" + c.Name + "」分類裡了，不能重複。";
        return null;
    }

    List<NameFormat> FormatsUsing(string cat) { return cfg.Formats.Where(f => !f.IsDefault && f.Categories.Contains(cat)).ToList(); }

    // ================= 分頁 4：名單（可以自己開名單） =================
    static readonly string[][] ListKinds = {
        new[] { NameList.KindCompany, "公司／廠商", "檔名裡出現這些名稱，就當成公司或廠商。" },
        new[] { NameList.KindRemark, "備註用語", "檔名中含有這些字的部分當成備註，例如「END已退場」。" },
        new[] { NameList.KindRemove, "要刪掉的字", "改名時把這些字從檔名拿掉，例如「最終版」「(複本)」。" },
        new[] { NameList.KindField, "自訂欄位", "檔名裡出現清單中的字，就能在「檔名格式」用〔名單名稱〕把它放到任何位置，例如名單「工區」：A棟、B棟。" },
    };
    static readonly HashSet<string> ReservedTokens = new HashSet<string> {
        "公司", "文件", "文件原名", "頻率", "頻率文字", "日期", "廠商", "廠商1", "廠商2", "編號", "編號文字", "備註", "備註文字", "其他", "名稱", "作業",
        "年", "西元年", "月", "月0", "日", "日0", "迄年", "迄西元年", "迄月", "迄月0", "迄日", "迄日0" };

    Control BuildListsPage()
    {
        var page = NewSplit("lists", Orientation.Vertical, 0.32);

        var left = new Card { Dock = DockStyle.Fill };
        var lr = Rows(SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
        var bAddList = B("＋ 新增名單", BtnKind.Primary);
        lr.Controls.Add(CardHeader(new Control[] { L("名單", LabelRole.Title) }, new Control[] { bAddList }), 0, 0);
        listList = new NiceList { Font = UI.BaseFont };
        listList.TitleOf = o => ((NameList)o).Name;
        listList.SubOf = o => { var l = (NameList)o; return NameList.KindName(l.Kind) + (l.Note.Length > 0 ? "・" + l.Note : ""); };
        listList.BadgeOf = o => ((NameList)o).Items.Count + " 個";
        lr.Controls.Add(listList, 0, 1);
        var lb = Flow();
        var bEditList = B("編輯", BtnKind.Soft); var bDelList = B("刪除", BtnKind.Danger);
        var bUp = B("↑", BtnKind.Ghost); var bDown = B("↓", BtnKind.Ghost);
        Tip(bUp, "往上移"); Tip(bDown, "往下移");
        lb.Controls.AddRange(new Control[] { bEditList, bDelList, bUp, bDown });
        lr.Controls.Add(lb, 0, 2);
        left.Controls.Add(lr);
        page.Panel1.Controls.Add(left);

        var right = new Card { Dock = DockStyle.Fill, AccentStrip = true };
        var rr = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent);
        lblListName = L("", LabelRole.Title); chipListKind = new Chip("", ChipKind.Info);
        var bEditList2 = B("編輯名單", BtnKind.Ghost);
        rr.Controls.Add(CardHeader(new Control[] { lblListName, chipListKind }, new Control[] { bEditList2 }), 0, 0);
        lblListNote = L("", LabelRole.Dim); lblListNote.MaximumSize = new Size(G.P(760), 0);
        rr.Controls.Add(lblListNote, 0, 1);
        lblListHint = L("", LabelRole.Dim); lblListHint.MaximumSize = new Size(G.P(760), 0);
        rr.Controls.Add(lblListHint, 0, 2);
        var ib = Flow();
        var bAddWord = B("＋ 新增", BtnKind.Primary); var bEditWord = B("編輯", BtnKind.Soft); var bDelWord = B("刪除", BtnKind.Danger); var bMove = B("移到其他名單…", BtnKind.Ghost);
        ib.Controls.AddRange(new Control[] { bAddWord, bEditWord, bDelWord, bMove });
        rr.Controls.Add(ib, 0, 3);
        wordGrid = NewGrid(true);
        wordGrid.Columns.Add(TextCol("Word", "內容（點兩下可以直接修改）", 100, false));
        rr.Controls.Add(wordGrid, 0, 4);
        right.Controls.Add(rr);
        page.Panel2.Controls.Add(right);

        FillListList(0);
        listList.SelectedIndexChanged += (s, e) => ShowList();
        listList.DoubleClick += (s, e) => Safe(EditList);
        bAddList.Click += (s, e) => Safe(() => {
            var l = ListDialog(null); if (l == null) return;
            cfg.Lists.Add(l); FillListList(cfg.Lists.Count - 1); Changed();
        });
        bEditList.Click += (s, e) => Safe(EditList);
        bEditList2.Click += (s, e) => Safe(EditList);
        bDelList.Click += (s, e) => Safe(() => {
            var l = CurList(); if (l == null) return;
            string warn = "";
            if (l.Kind == NameList.KindField && cfg.Formats.Exists(f => f.Template.Contains("{" + l.Name + "}")))
                warn = "\r\n有檔名格式用到〔" + l.Name + "〕，刪除後那個位置會變成空的。";
            if (!UI.Confirm(this, "刪除名單", "要刪除「" + l.Name + "」和裡面的 " + l.Items.Count + " 個內容嗎？" + warn, "刪除", "取消")) return;
            int i = cfg.Lists.IndexOf(l); cfg.Lists.Remove(l);
            FillListList(Math.Min(i, cfg.Lists.Count - 1)); Changed();
        });
        EventHandler move = (s, e) => {
            var l = CurList(); if (l == null) return;
            int i = cfg.Lists.IndexOf(l), j = i + (s == bUp ? -1 : 1);
            if (j < 0 || j >= cfg.Lists.Count) return;
            cfg.Lists[i] = cfg.Lists[j]; cfg.Lists[j] = l;
            FillListList(j); Changed();
        };
        bUp.Click += move; bDown.Click += move;
        bAddWord.Click += (s, e) => Safe(() => {
            var l = CurList(); if (l == null) { UI.Info(this, "新增", "請先新增或選一個名單。"); return; }
            var v = UI.Prompt(this, "新增到「" + l.Name + "」", "可以一次加很多個，一行一個。", new[] { "內容" }, new[] { "" }, new[] { true },
                              vals => vals[0].Trim().Length == 0 ? "內容不能是空的。" : null);
            if (v == null) return;
            var dup = new List<string>();
            foreach (var line in v[0].Split('\n'))
            {
                var w = line.Trim(); if (w.Length == 0) continue;
                if (l.Items.Contains(w)) { dup.Add(w); continue; }
                l.Items.Add(w);
            }
            ShowList(); listList.Invalidate(); Changed();
            if (dup.Count > 0) UI.Info(this, "新增", "這些已經在名單裡了，沒有重複加入：\r\n" + string.Join("、", dup.ToArray()));
        });
        bEditWord.Click += (s, e) => Safe(() => {
            var l = CurList(); if (l == null || wordGrid.CurrentRow == null) return;
            int i = wordGrid.CurrentRow.Index; string old = l.Items[i];
            var v = UI.Prompt(this, "編輯", null, new[] { "內容" }, new[] { old }, null,
                              vals => vals[0].Length == 0 ? "內容不能是空的。" : (vals[0] != old && l.Items.Contains(vals[0]) ? "「" + vals[0] + "」已經在名單裡了。" : null));
            if (v == null) return;
            l.Items[i] = v[0]; ShowList(); Changed();
        });
        bDelWord.Click += (s, e) => {
            var l = CurList(); if (l == null || wordGrid.SelectedRows.Count == 0) return;
            var del = new List<string>(); foreach (DataGridViewRow gr in wordGrid.SelectedRows) del.Add((string)gr.Tag);
            if (!UI.Confirm(this, "刪除", "要從「" + l.Name + "」刪除 " + string.Join("、", del.ToArray()) + " 嗎？", "刪除", "取消")) return;
            foreach (var w in del) l.Items.Remove(w);
            ShowList(); listList.Invalidate(); Changed();
        };
        bMove.Click += (s, e) => Safe(() => {
            var l = CurList(); if (l == null || wordGrid.SelectedRows.Count == 0) return;
            var others = cfg.Lists.Where(x => x != l).ToList();
            if (others.Count == 0) { UI.Info(this, "移到其他名單", "目前只有一個名單。"); return; }
            int ch = UI.Choose(this, "移到其他名單", "要把選取的內容移到哪個名單？", others.Select(x => x.Name + "（" + NameList.KindName(x.Kind) + "）").Concat(new[] { "取消" }).ToArray());
            if (ch < 0 || ch >= others.Count) return;
            foreach (DataGridViewRow gr in wordGrid.SelectedRows) { var w = (string)gr.Tag; l.Items.Remove(w); if (!others[ch].Items.Contains(w)) others[ch].Items.Add(w); }
            ShowList(); listList.Invalidate(); Changed();
        });
        wordGrid.CellEndEdit += (s, e) => {
            var l = CurList(); if (l == null) return;
            var gr = wordGrid.Rows[e.RowIndex]; string old = (string)gr.Tag;
            string v = Convert.ToString(gr.Cells[0].Value ?? "").Trim();
            if (v == old) return;
            if (v.Length == 0 || l.Items.Contains(v)) { gr.Cells[0].Value = old; if (v.Length > 0) UI.Info(this, "名單", "「" + v + "」已經在名單裡了。"); return; }
            l.Items[l.Items.IndexOf(old)] = v; gr.Tag = v; Changed();
        };
        return page;
    }

    NameList CurList() { return listList.SelectedItem as NameList; }

    void FillListList(int select)
    {
        listList.BeginUpdate(); listList.Items.Clear();
        foreach (var l in cfg.Lists) listList.Items.Add(l);
        listList.EndUpdate();
        if (cfg.Lists.Count > 0) listList.SelectedIndex = Math.Max(0, Math.Min(select, cfg.Lists.Count - 1));
        ShowList();
    }

    void ShowList()
    {
        var l = CurList();
        lblListName.Text = l == null ? "（還沒有名單，按左邊「＋ 新增名單」）" : l.Name;
        chipListKind.Text = l == null ? "" : NameList.KindName(l.Kind); chipListKind.Visible = l != null;
        lblListNote.Text = l == null ? "" : l.Note; lblListNote.Visible = l != null && l.Note.Length > 0;
        string hint = "";
        if (l != null)
        {
            foreach (var k in ListKinds) if (k[0] == l.Kind) hint = k[2];
            if (l.Kind == NameList.KindField)
            {
                bool used = cfg.Formats.Exists(f => f.Template.Contains("{" + l.Name + "}"));
                hint += used ? "\r\n✔ 已經有檔名格式用到〔" + l.Name + "〕。" : "\r\n⚠ 還沒有檔名格式用到〔" + l.Name + "〕，這些字目前會從新檔名消失。請到「檔名格式」點「更多…」插入〔" + l.Name + "〕。";
            }
        }
        lblListHint.Text = hint;
        wordGrid.Rows.Clear();
        if (l != null) foreach (var w in l.Items) { int i = wordGrid.Rows.Add(w); wordGrid.Rows[i].Tag = w; }
        UI.StyleGrid(wordGrid);
        if (chipListKind.Parent != null) { chipListKind.BackColor = Theme.Card; chipListKind.Invalidate(); }
    }

    void EditList()
    {
        var l = CurList(); if (l == null) return;
        string oldName = l.Name;
        var r = ListDialog(l); if (r == null) return;
        // 自訂欄位改名時，檔名格式和學到的規則裡的〔舊名〕也一起改
        if (oldName != r.Name && l.Kind == NameList.KindField)
        {
            foreach (var f in cfg.Formats) f.Template = f.Template.Replace("{" + oldName + "}", "{" + r.Name + "}");
            foreach (var x in cfg.LearnedRules) x.Template = x.Template.Replace("{" + oldName + "}", "{" + r.Name + "}");
        }
        l.Name = r.Name; l.Kind = r.Kind; l.Note = r.Note;
        FillListList(cfg.Lists.IndexOf(l)); FillLearnGrid(); Changed();
    }

    // 新增／編輯名單：名稱、用途、註解
    NameList ListDialog(NameList existing)
    {
        using (var f = UI.NewDialog(this, existing == null ? "新增名單" : "編輯名單"))
        {
            var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, G.P(560)));
            int r = 0;
            var name = new InputBox(existing != null ? existing.Name : "");
            t.Controls.Add(new TLabel("名單名稱") { Margin = new Padding(G.P(3), G.P(10), G.P(12), G.P(3)) }, 0, r); t.Controls.Add(name, 1, r++);
            var kinds = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
            var radios = new List<TRadio>();
            foreach (var k in ListKinds)
            {
                var rb = new TRadio(k[1]) { Tag = k[0], Checked = (existing != null ? existing.Kind : NameList.KindCompany) == k[0] };
                radios.Add(rb); kinds.Controls.Add(rb);
                kinds.Controls.Add(new TLabel(k[2], LabelRole.Dim) { MaximumSize = new Size(G.P(520), 0), Margin = new Padding(G.P(32), 0, G.P(3), G.P(6)) });
            }
            t.Controls.Add(new TLabel("用途") { Margin = new Padding(G.P(3), G.P(10), G.P(12), G.P(3)) }, 0, r); t.Controls.Add(kinds, 1, r++);
            var note = new InputBox(existing != null ? existing.Note : "", true) { Height = G.P(80) };
            t.Controls.Add(new TLabel("註解") { Margin = new Padding(G.P(3), G.P(10), G.P(12), G.P(3)) }, 0, r); t.Controls.Add(note, 1, r++);
            t.Controls.Add(new TLabel("註解可以不填，有填才會顯示。", LabelRole.Dim), 1, r++);
            var err = new TLabel("", LabelRole.Danger); t.Controls.Add(err, 1, r++);
            var flow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var ok = new FlatBtn("儲存", BtnKind.Primary); var cancel = new FlatBtn("取消");
            flow.Controls.Add(cancel); flow.Controls.Add(ok);
            t.Controls.Add(flow, 0, r); t.SetColumnSpan(flow, 2);
            f.Controls.Add(t);
            NameList result = null;
            ok.Click += (s, e) => {
                string n = name.Text.Trim();
                string kind = radios.First(x => x.Checked).Tag as string;
                if (n.Length == 0) { err.Text = "名單名稱不能是空的。"; return; }
                if (cfg.Lists.Exists(x => x != existing && x.Name == n)) { err.Text = "已經有叫「" + n + "」的名單了。"; return; }
                if (kind == NameList.KindField && (ReservedTokens.Contains(n) || n.IndexOfAny(new[] { '{', '}', '〔', '〕' }) >= 0))
                { err.Text = "自訂欄位的名稱不能是「" + n + "」（和內建欄位重複或有括號），請換一個名字。"; return; }
                result = new NameList { Name = n, Kind = kind, Note = note.Text.Trim(), Items = existing != null ? existing.Items : new List<string>() };
                f.Close();
            };
            cancel.Click += (s, e) => f.Close();
            f.CancelButton = cancel;
            UI.Apply(f);
            foreach (Control c in t.Controls) { var tl = c as TLabel; if (tl != null) tl.ApplyFont(Font); }
            foreach (Control c in kinds.Controls) { var tl = c as TLabel; if (tl != null) tl.ApplyFont(Font); }
            f.Shown += (s, e) => name.Box.Focus();
            f.ShowDialog(this);
            return result;
        }
    }

    // ================= 分頁 5：檔名格式 =================
    static readonly string[] QuickTokens = { "公司", "文件", "頻率", "日期", "廠商1", "廠商2", "編號", "備註", "文件原名" };

    Control BuildFormatPage()
    {
        var page = NewSplit("format", Orientation.Vertical, 0.3);

        var left = new Card { Dock = DockStyle.Fill };
        var lr = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
        var bAdd = B("＋ 新增格式", BtnKind.Primary);
        lr.Controls.Add(CardHeader(new Control[] { L("格式", LabelRole.Title) }, new Control[] { bAdd }), 0, 0);
        lr.Controls.Add(new TLabel("每一組格式可以指定給「名稱對照」裡的分類，沒指定的文件用「預設格式」。", LabelRole.Dim) { MaximumSize = new Size(G.P(330), 0) }, 0, 1);
        fmtList = new NiceList { Font = UI.BaseFont };
        fmtList.TitleOf = o => ((NameFormat)o).Name;
        fmtList.BadgeOf = o => ((NameFormat)o).IsDefault ? "預設" : "";
        fmtList.SubOf = o => {
            var f = (NameFormat)o;
            if (f.IsDefault) return "沒有指定格式的文件都用這個";
            return f.Categories.Count == 0 ? "還沒指定分類（目前不會用到）" : "套用到：" + string.Join("、", f.Categories.ToArray());
        };
        lr.Controls.Add(fmtList, 0, 2);
        var lb = Flow();
        var bCopy = B("複製", BtnKind.Soft); var bRename = B("改名", BtnKind.Soft); var bDel = B("刪除", BtnKind.Danger);
        lb.Controls.AddRange(new Control[] { bCopy, bRename, bDel });
        lr.Controls.Add(lb, 0, 3);
        left.Controls.Add(lr);
        page.Panel1.Controls.Add(left);

        var right = new Card { Dock = DockStyle.Fill, AccentStrip = true, Padding = new Padding(G.P(18), G.P(12), G.P(8), G.P(12)) };
        var ed = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(0, 0, G.P(12), 0) };
        ed.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int r = 0;
        lblFmtTitle = L("", LabelRole.Title);
        ed.Controls.Add(lblFmtTitle, 0, r++);

        ed.Controls.Add(Section("① 套用到哪些分類"), 0, r++);
        fmtCats = Flow();
        ed.Controls.Add(fmtCats, 0, r++);
        lblFmtCatsHint = L("", LabelRole.Dim); lblFmtCatsHint.MaximumSize = new Size(G.P(760), 0);
        ed.Controls.Add(lblFmtCatsHint, 0, r++);

        ed.Controls.Add(Section("② 新檔名長怎樣"), 0, r++);
        tbFmtTpl = new InputBox(); tbFmtTpl.Dock = DockStyle.Top;
        ed.Controls.Add(tbFmtTpl, 0, r++);
        var tokens = Flow();
        tokens.Controls.Add(L("點一下插入：", LabelRole.Dim));
        foreach (var tk in QuickTokens)
        {
            var b = B("〔" + tk + "〕", BtnKind.Soft); string tok = "〔" + tk + "〕";
            b.Click += (s, e) => InsertToken(tbFmtTpl, tok);
            tokens.Controls.Add(b);
        }
        var more = B("更多…", BtnKind.Ghost);
        more.Click += (s, e) => {
            var menu = new ContextMenuStrip();
            foreach (var fn in Core.FieldNames(cfg))
            { string tok = "〔" + fn + "〕"; menu.Items.Add(tok + "　（自訂欄位）", null, (s2, e2) => InsertToken(tbFmtTpl, tok)); }
            if (Core.FieldNames(cfg).Count > 0) menu.Items.Add(new ToolStripSeparator());
            foreach (var t in new[] { "廠商", "頻率文字", "編號文字", "備註文字", "年", "西元年", "月", "月0", "日", "日0", "迄月", "迄月0", "迄日", "迄日0" })
            { string tok = "〔" + t + "〕"; menu.Items.Add(tok, null, (s2, e2) => InsertToken(tbFmtTpl, tok)); }
            UI.StyleMenu(menu);
            menu.Show(more, new Point(0, more.Height));
        };
        tokens.Controls.Add(more);
        ed.Controls.Add(tokens, 0, r++);
        ed.Controls.Add(new TLabel("〔 〕裡的是會自動帶入的欄位，其他文字（例如 -、_、固定的字）照樣保留。欄位沒有值時（例如沒有廠商），它前面的「-」「_」會自動拿掉。", LabelRole.Dim) { MaximumSize = new Size(G.P(760), 0) }, 0, r++);

        ed.Controls.Add(Section("③ 日期寫法"), 0, r++);
        fmtDateFlow = Flow(); fmtDateFlow.FlowDirection = FlowDirection.TopDown; fmtDateFlow.WrapContents = false;
        foreach (var st in DateStyle.All)
        {
            var rb = new TRadio(st.Name + "　　（年月：" + Sample(st.Month) + "　單一天：" + Sample(st.Single) + "）") { Tag = st.Id };
            rb.CheckedChanged += (s, e) => { if (((TRadio)s).Checked) PickDateStyle((string)((TRadio)s).Tag); };
            fmtDateFlow.Controls.Add(rb);
        }
        var rbCustom = new TRadio("自訂（自己設定每一種日期的寫法）") { Tag = "custom" };
        rbCustom.CheckedChanged += (s, e) => { if (rbCustom.Checked) PickDateStyle("custom"); };
        fmtDateFlow.Controls.Add(rbCustom);
        ed.Controls.Add(fmtDateFlow, 0, r++);
        fmtCustomDates = Flow(); fmtCustomDates.FlowDirection = FlowDirection.TopDown; fmtCustomDates.WrapContents = false; fmtCustomDates.Visible = false;
        fmtDateBoxes = new InputBox[5];
        string[] dl = { "日期區間", "跨年區間", "年月", "單一天", "只有年" };
        for (int i = 0; i < 5; i++)
        {
            var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Width = G.P(700), Margin = new Padding(0) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, G.P(90))); row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, G.P(560)));
            fmtDateBoxes[i] = new InputBox();
            row.Controls.Add(L(dl[i]) , 0, 0); row.Controls.Add(fmtDateBoxes[i], 1, 0);
            fmtCustomDates.Controls.Add(row);
            int k = i; fmtDateBoxes[i].Box.TextChanged += (s, e) => { if (!fmtLoading) { var f = CurFmt(); if (f != null) { SetDatePart(f, k, fmtDateBoxes[k].Text); Changed(); } } };
        }
        fmtCustomDates.Controls.Add(new TLabel("日期代碼：〔年〕民國年　〔西元年〕　〔月〕5　〔月0〕05　〔日〕1　〔日0〕01；結束日前面加「迄」，例如〔迄月〕〔迄日0〕", LabelRole.Dim) { MaximumSize = new Size(G.P(760), 0) });
        ed.Controls.Add(fmtCustomDates, 0, r++);
        cbFmtMonth = new TCheck("日期區間剛好是整個月（1 號到月底）時，只寫年月");
        cbFmtMonth.CheckedChanged += (s, e) => { if (!fmtLoading) { var f = CurFmt(); if (f != null) { f.UseMonthFormat = cbFmtMonth.Checked; Changed(); } } };
        ed.Controls.Add(cbFmtMonth, 0, r++);

        ed.Controls.Add(Section("④ 預覽"), 0, r++);
        fmtPreview = Flow(); fmtPreview.FlowDirection = FlowDirection.TopDown; fmtPreview.WrapContents = false;
        ed.Controls.Add(fmtPreview, 0, r++);

        fmtEditor = new ScrollHost(ed);
        right.Controls.Add(fmtEditor);
        page.Panel2.Controls.Add(right);

        FillFmtList(0);
        fmtList.SelectedIndexChanged += (s, e) => ShowFormat();
        tbFmtTpl.Box.TextChanged += (s, e) => {
            if (fmtLoading) return; var f = CurFmt(); if (f == null) return;
            f.Template = RuleEditor.ToTemplate(tbFmtTpl.Text); Changed();
        };
        bAdd.Click += (s, e) => Safe(() => {
            var v = UI.Prompt(this, "新增格式", "取一個好認的名字，例如「檢查表格式」。建立後再勾選要套用的分類。", new[] { "格式名稱" }, new[] { "" }, null, vals => ValidateFmtName(vals[0], null));
            if (v == null) return;
            var f = cfg.DefaultFormat().Copy(); f.Name = v[0]; f.IsDefault = false; f.Categories.Clear();
            cfg.Formats.Add(f); FillFmtList(cfg.Formats.Count - 1); Changed();
        });
        bCopy.Click += (s, e) => Safe(() => {
            var cur = CurFmt(); if (cur == null) return;
            var v = UI.Prompt(this, "複製格式", "複製「" + cur.Name + "」成新的格式。", new[] { "新格式名稱" }, new[] { cur.Name + " 副本" }, null, vals => ValidateFmtName(vals[0], null));
            if (v == null) return;
            var f = cur.Copy(); f.Name = v[0]; f.IsDefault = false; f.Categories.Clear();
            cfg.Formats.Add(f); FillFmtList(cfg.Formats.Count - 1); Changed();
        });
        bRename.Click += (s, e) => Safe(() => {
            var cur = CurFmt(); if (cur == null) return;
            var v = UI.Prompt(this, "格式改名", null, new[] { "格式名稱" }, new[] { cur.Name }, null, vals => ValidateFmtName(vals[0], cur));
            if (v == null) return;
            cur.Name = v[0]; FillFmtList(cfg.Formats.IndexOf(cur)); Changed();
        });
        bDel.Click += (s, e) => {
            var cur = CurFmt(); if (cur == null) return;
            if (cur.IsDefault) { UI.Info(this, "刪除格式", "預設格式不能刪除，沒有指定格式的文件都會用它。"); return; }
            if (!UI.Confirm(this, "刪除格式", "要刪除「" + cur.Name + "」嗎？套用到它的分類會改用預設格式。", "刪除", "取消")) return;
            int i = cfg.Formats.IndexOf(cur); cfg.Formats.Remove(cur); FillFmtList(Math.Max(0, i - 1)); Changed();
        };
        return page;
    }

    static TLabel Section(string text)
    {
        return new TLabel(text, LabelRole.Accent) { Margin = new Padding(G.P(3), G.P(18), G.P(3), G.P(4)), Font = new Font(UI.BaseFont, FontStyle.Bold) };
    }
    static string Sample(string tpl)
    {
        return tpl.Replace("{年}", "115").Replace("{西元年}", "2026").Replace("{月}", "5").Replace("{月0}", "05").Replace("{日}", "1").Replace("{日0}", "01");
    }
    static void InsertToken(InputBox box, string tok)
    {
        int at = box.Box.SelectionStart;
        box.Box.Text = box.Box.Text.Remove(at, box.Box.SelectionLength).Insert(at, tok);
        box.Box.SelectionStart = at + tok.Length; box.Box.Focus();
    }
    static void SetDatePart(NameFormat f, int k, string friendly)
    {
        string v = RuleEditor.ToTemplate(friendly);
        switch (k) { case 0: f.RangeFormat = v; break; case 1: f.CrossYearFormat = v; break; case 2: f.MonthFormat = v; break; case 3: f.SingleFormat = v; break; default: f.YearFormat = v; break; }
    }
    string ValidateFmtName(string name, NameFormat self)
    {
        if (name.Length == 0) return "格式名稱不能是空的。";
        foreach (var f in cfg.Formats) if (f != self && f.Name == name) return "已經有叫「" + name + "」的格式了。";
        return null;
    }

    NameFormat CurFmt() { return fmtList.SelectedItem as NameFormat; }

    void FillFmtList(int select)
    {
        fmtList.BeginUpdate(); fmtList.Items.Clear();
        foreach (var f in cfg.Formats) fmtList.Items.Add(f);
        fmtList.EndUpdate();
        if (cfg.Formats.Count > 0) fmtList.SelectedIndex = Math.Max(0, Math.Min(select, cfg.Formats.Count - 1));
        ShowFormat();
    }

    void ShowFormat()
    {
        var f = CurFmt(); if (f == null || fmtCats == null) return;
        fmtLoading = true;
        lblFmtTitle.Text = f.Name + (f.IsDefault ? "（預設格式）" : "");
        fmtCats.Controls.Clear();
        if (f.IsDefault)
            lblFmtCatsHint.Text = "預設格式不用指定分類：沒有指定格式的分類，以及不在任何分類裡的文件，都會用這個格式。";
        else
        {
            foreach (var c in cfg.Categories)
            {
                var cb = new TCheck(c.Name, f.Categories.Contains(c.Name)) { Font = Font };
                string cat = c.Name;
                cb.CheckedChanged += (s, e) => {
                    if (fmtLoading) return;
                    if (cb.Checked)
                    {
                        foreach (var o in cfg.Formats) if (o != f) o.Categories.Remove(cat);   // 一個分類只能用一種格式
                        if (!f.Categories.Contains(cat)) f.Categories.Add(cat);
                    }
                    else f.Categories.Remove(cat);
                    fmtList.Invalidate(); ShowFormatHint(f); Changed();
                };
                fmtCats.Controls.Add(cb);
            }
            ShowFormatHint(f);
        }
        tbFmtTpl.Text = Core.FriendlyTemplate(f.Template);
        foreach (Control c in fmtDateFlow.Controls) { var rb = c as TRadio; if (rb != null) rb.Checked = (string)rb.Tag == (DateStyle.Find(f.DateStyleId) != null ? f.DateStyleId : "custom"); }
        string[] parts = { f.RangeFormat, f.CrossYearFormat, f.MonthFormat, f.SingleFormat, f.YearFormat };
        for (int i = 0; i < 5; i++) fmtDateBoxes[i].Text = Core.FriendlyTemplate(parts[i]);
        fmtCustomDates.Visible = DateStyle.Find(f.DateStyleId) == null;
        cbFmtMonth.Checked = f.UseMonthFormat;
        fmtLoading = false;
        UI.Apply(fmtCats, Theme.Card);   // 只替新加的勾選框上色，不用整頁重來
        UpdateFormatPreview();
    }

    void ShowFormatHint(NameFormat f)
    {
        var taken = new List<string>();
        foreach (var c in cfg.Categories)
            foreach (var o in cfg.Formats) if (o != f && !o.IsDefault && o.Categories.Contains(c.Name)) taken.Add(c.Name + "→" + o.Name);
        lblFmtCatsHint.Text = (cfg.Categories.Count == 0 ? "還沒有分類，請先到「名稱對照」新增分類。" : "一個分類只能用一種格式，勾選後會從其他格式移過來。") +
                              (taken.Count > 0 ? "\r\n目前其他格式使用中：" + string.Join("　", taken.ToArray()) : "");
    }

    void PickDateStyle(string id)
    {
        if (fmtLoading) return;
        var f = CurFmt(); if (f == null) return;
        var st = DateStyle.Find(id);
        if (st != null) f.ApplyStyle(st); else f.DateStyleId = "custom";
        fmtCustomDates.Visible = st == null;
        fmtLoading = true;
        string[] parts = { f.RangeFormat, f.CrossYearFormat, f.MonthFormat, f.SingleFormat, f.YearFormat };
        for (int i = 0; i < 5; i++) fmtDateBoxes[i].Text = Core.FriendlyTemplate(parts[i]);
        fmtLoading = false;
        Changed();
    }

    void UpdateFormatPreview()
    {
        var f = CurFmt(); if (f == null || fmtPreview == null) return;
        var map = Core.BuildMap(cfg);
        var samples = new List<string>();
        int scanned = 0;
        foreach (var r in rows)
        {
            if (++scanned > 300) break;   // 檔案很多時只看前 300 個找例子，不然切到這頁會卡
            var p = Core.Process(r.Stem, cfg, map);
            if (p.Ok && p.UsedRule == null && p.Format == f) samples.Add(r.Stem);
            if (samples.Count >= 6) break;
        }
        bool fromList = samples.Count > 0;
        if (!fromList)
        {
            // 清單裡沒有這個格式的檔案，就用分類裡的名稱自己造幾個例子
            var docs = new List<string>();
            foreach (var c in cfg.Categories)
                if ((f.IsDefault && FormatsUsing(c.Name).Count == 0) || f.Categories.Contains(c.Name))
                    foreach (var it in c.Items) if (docs.Count < 3) docs.Add(it.From);
            if (docs.Count == 0) docs.Add(f.IsDefault ? "入場申請單" : "檢查表");
            string[] dates = { "1150501-0531", "1150510-0520", "1150320", "11504" };
            for (int i = 0; i < docs.Count; i++)
            {
                samples.Add("甲公司-" + docs[i] + dates[i % dates.Length] + "(乙公司)");
                if (i == 0) samples.Add("甲公司-" + docs[i] + "(月)" + dates[3]);
            }
        }
        var c2 = cfg.Clone(); c2.LearnedRules = new List<Learned>();
        fmtPreview.SuspendLayout(); fmtPreview.Controls.Clear();
        fmtPreview.Controls.Add(L(fromList ? "清單裡用這個格式的檔案：" : "範例（清單裡還沒有用這個格式的檔案）：", LabelRole.Dim));
        foreach (var s in samples)
        {
            var p = Core.Process(s, c2, map);
            var line = Flow(); line.WrapContents = false;
            line.Controls.Add(L(s, LabelRole.Dim));
            line.Controls.Add(L("→", LabelRole.Accent));
            line.Controls.Add(p.Ok ? (Control)L(p.Format == f ? p.Final : p.Final + "（這個文件用的是「" + p.Format.Name + "」）", LabelRole.Text) : L("無法辨識：" + p.Error, LabelRole.Danger));
            fmtPreview.Controls.Add(line);
        }
        fmtPreview.ResumeLayout();
        UI.Apply(fmtEditor.Parent); ApplyFonts(fmtPreview);
    }

    // ================= 分頁 6：外觀 =================
    // ================= 設定：外觀、更新 =================
    PillTabs settingsTabs;
    Control BuildSettingsPage()
    {
        var page = Rows(SizeType.AutoSize, SizeType.Percent);
        settingsTabs = new PillTabs { Font = UI.BaseFont, Margin = new Padding(G.P(4), G.P(2), 0, G.P(8)), Anchor = AnchorStyles.Left | AnchorStyles.Top };
        settingsTabs.Items.AddRange(new[] { "外觀", "更新" });
        settingsTabs.Size = settingsTabs.GetPreferredSize(Size.Empty);
        page.Controls.Add(settingsTabs, 0, 0);
        var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        var look = BuildLookSection(); var upd = BuildUpdateSection();
        look.Dock = DockStyle.Fill; upd.Dock = DockStyle.Fill; upd.Visible = false;
        host.Controls.Add(look); host.Controls.Add(upd);
        page.Controls.Add(host, 0, 1);
        settingsTabs.SelectedIndexChanged += (s, e) => Safe(() => {
            var show = settingsTabs.SelectedIndex == 1 ? upd : look;
            Redraw(host, false);
            try { show.Visible = true; show.BringToFront(); (show == look ? upd : look).Visible = false; }
            finally { Redraw(host, true); host.Invalidate(true); }
        });
        return page;
    }

    Control BuildLookSection()
    {
        var stack = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var mode = new Card { Dock = DockStyle.Top, AutoSize = true };
        var mr = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize); mr.AutoSize = true;
        mr.Controls.Add(L("顯示模式", LabelRole.Title), 0, 0);
        mr.Controls.Add(L("「跟隨系統」會照 Windows 設定裡的亮色／暗色自動切換。", LabelRole.Dim), 0, 1);
        modeTiles = Flow();
        mr.Controls.Add(modeTiles, 0, 2);
        mode.Controls.Add(mr);
        stack.Controls.Add(mode, 0, 0);

        var color = new Card { Dock = DockStyle.Top, AutoSize = true };
        var cr = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize); cr.AutoSize = true;
        cr.Controls.Add(L("主題色", LabelRole.Title), 0, 0);
        cr.Controls.Add(L("按鈕、選取的項目和重點文字會用這個顏色。也可以用色環自己挑。", LabelRole.Dim), 0, 1);
        colorTiles = Flow();
        cr.Controls.Add(colorTiles, 0, 2);
        color.Controls.Add(cr);
        stack.Controls.Add(color, 0, 1);

        BuildLookTiles();
        return new ScrollHost(stack);
    }

    Control BuildUpdateSection()
    {
        var stack = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var cur = new Card { Dock = DockStyle.Top, AutoSize = true };
        var ur = Rows(SizeType.AutoSize, SizeType.AutoSize); ur.AutoSize = true;
        var bCheck = B("檢查更新", BtnKind.Primary);
        lblAboutVer = L("目前版本 v" + Updater.CurrentText, LabelRole.Dim);
        ur.Controls.Add(CardHeader(new Control[] { L("更新", LabelRole.Title), lblAboutVer }, new Control[] { bCheck }), 0, 0);
        ur.Controls.Add(new TLabel("程式每次開啟都會自動檢查新版本，有的話上方會出現提示，按「立即更新」就會自動下載、換新並重新開啟。你的設定、學到的規則和改名紀錄都會保留。", LabelRole.Dim) { MaximumSize = new Size(G.P(880), 0) }, 0, 1);
        cur.Controls.Add(ur);
        stack.Controls.Add(cur, 0, 0);
        bCheck.Click += (s, e) => CheckUpdate(true);

        var about = new Card { Dock = DockStyle.Top, AutoSize = true };
        var ar = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize); ar.AutoSize = true;
        ar.Controls.Add(L("更新紀錄", LabelRole.Title), 0, 0);
        ar.Controls.Add(new TLabel("版本號是「大型.中型.小型」：介面或架構大改版時第一碼加 1，新增功能時第二碼加 1，修正或微調時第三碼加 1。", LabelRole.Dim) { MaximumSize = new Size(G.P(880), 0) }, 0, 1);
        var log = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Dock = DockStyle.Fill, Margin = new Padding(0, G.P(8), 0, 0) };
        log.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); log.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); log.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int i = 0;
        foreach (var e in Changelog.Entries)
        {
            log.Controls.Add(new TLabel("v" + e[0], e[0] == Updater.CurrentText ? LabelRole.Accent : LabelRole.Text) { Font = new Font(UI.BaseFont, FontStyle.Bold) }, 0, i);
            log.Controls.Add(new Chip(e[1], e[1] == "大型" ? ChipKind.Accent : e[1] == "中型" ? ChipKind.Info : ChipKind.Neutral), 1, i);
            log.Controls.Add(new TLabel(e[2], LabelRole.Dim) { MaximumSize = new Size(G.P(880), 0) }, 2, i);
            i++;
        }
        ar.Controls.Add(log, 0, 2);
        about.Controls.Add(ar);
        stack.Controls.Add(about, 0, 1);
        return new ScrollHost(stack);
    }

    readonly List<KeyValuePair<string, Tile>> modeTileList = new List<KeyValuePair<string, Tile>>(), colorTileList = new List<KeyValuePair<string, Tile>>();
    Tile customTile;
    void UpdateLookTiles()
    {
        if (customTile == null) { BuildLookTiles(); return; }
        foreach (var kv in modeTileList)
        {
            kv.Value.Selected = cfg.ThemeMode == kv.Key;
            if (kv.Key == "system") kv.Value.Sub = "目前：" + (Theme.SystemIsDark() ? "暗色" : "亮色");
        }
        foreach (var kv in colorTileList) kv.Value.Selected = cfg.Accent == kv.Key;
        var custom = Theme.ParseHex(cfg.CustomAccent);
        customTile.Swatch = custom ?? Color.FromArgb(200, 200, 200);
        customTile.Sub = custom != null ? Theme.Hex(custom.Value) : "用色環挑選";
        customTile.Selected = cfg.Accent == "custom";
    }
    void BuildLookTiles()
    {
        modeTileList.Clear(); colorTileList.Clear();
        modeTiles.Controls.Clear();
        foreach (var m in new[] { new[] { "system", "◐", "跟隨系統", "目前：" + (Theme.SystemIsDark() ? "暗色" : "亮色") }, new[] { "light", "☀", "亮色", "白色背景" }, new[] { "dark", "☾", "暗色", "深色背景" } })
        {
            var t = new Tile { Glyph = m[1], Title = m[2], Sub = m[3], Size = new Size(G.P(220), G.P(70)), Selected = cfg.ThemeMode == m[0], Font = Font };
            string id = m[0];
            t.Click += (s, e) => { cfg.ThemeMode = id; ApplyTheme(); };
            modeTiles.Controls.Add(t); modeTileList.Add(new KeyValuePair<string, Tile>(id, t));
        }
        colorTiles.Controls.Clear();
        foreach (var p in Theme.Palettes)
        {
            var t = new Tile { Swatch = p.Accent, Title = p.Name, Size = new Size(G.P(170), G.P(58)), Selected = cfg.Accent == p.Name, Font = Font };
            string name = p.Name;
            t.Click += (s, e) => { cfg.Accent = name; ApplyTheme(); };
            colorTiles.Controls.Add(t); colorTileList.Add(new KeyValuePair<string, Tile>(name, t));
        }
        var custom = Theme.ParseHex(cfg.CustomAccent);
        var ct = new Tile { Swatch = custom ?? Color.FromArgb(200, 200, 200), Title = "自訂顏色…", Sub = custom != null ? Theme.Hex(custom.Value) : "用色環挑選", Size = new Size(G.P(200), G.P(58)), Selected = cfg.Accent == "custom", Font = Font };
        ct.Click += (s, e) => {
            var c = UI.PickColor(this, Theme.Accent);
            if (c == null) return;
            cfg.CustomAccent = Theme.Hex(c.Value); cfg.Accent = "custom"; ApplyTheme();
        };
        colorTiles.Controls.Add(ct); customTile = ct;
    }

    void ApplyTheme()
    {
        using (Perf.Begin("切換配色"))
        {
            Theme.Load(cfg);
            Cursor = Cursors.WaitCursor;
            Redraw(this, false);   // 全部換好顏色再一次畫出來
            try
            {
                UpdateLookTiles();
                UI.Apply(this);
                foreach (var p in pages) pageGen[p] = Theme.Gen;
                Perf.Mark("上色");
                RecolorLearnGrid(); ShowCategory(); UpdateTest();
                if (viewer != null && !viewer.IsDisposed) viewer.Recolor();
                mshown = null; SchedulePreview();
                Perf.Mark("表格");
                Theme.StyleTitleBar(this);
            }
            finally { Redraw(this, true); Cursor = Cursors.Default; Invalidate(true); Update(); }
            // 換配色不會影響檔名，所以不用重算檔案清單，只要存設定
            saveTimer.Stop(); saveTimer.Start();
        }
    }

    // ================= 設定 =================
    static Settings LoadSettings()
    {
        Settings c = null;
        try
        {
            if (File.Exists(SettingsPath))
                using (var fs = File.OpenRead(SettingsPath))
                    c = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(fs);
        }
        catch { }
        bool fresh = c == null;
        if (c == null) c = new Settings();
        if (c.Rules == null) c.Rules = new List<Rule>();
        c.Rules.RemoveAll(r => r == null || string.IsNullOrEmpty(r.Find));   // 舊版「尋找→取代」空規則沒有作用，直接清掉（這個區塊已經從畫面拿掉）
        if (c.LearnedRules == null) c.LearnedRules = new List<Learned>();
        if (!fresh && c.Version < 2)
        {   // 很舊的版本：換成新的檔名格式，並補上新的對照
            c.NameTemplate = Settings.DefaultTemplate;
            c.WorkMap = MergeDefaultMap(c.WorkMap);
            if (string.IsNullOrEmpty(c.YearFormat)) c.YearFormat = "{年}年";
            c.Rules.RemoveAll(r => !r.Enabled && (r.Note ?? "").StartsWith("範例"));
            c.Version = 3;
        }
        else if (c.Version == 2)
        {   // 第 2 版：沒改過的檔名格式補上 {備註}
            if (c.NameTemplate == Settings.V2Template) c.NameTemplate = Settings.DefaultTemplate;
            if (string.IsNullOrEmpty(c.Remarks)) c.Remarks = Settings.DefaultRemarks;
            c.WorkMap = MergeDefaultMap(c.WorkMap);
            c.Version = 3;
        }
        if (c.Version < 4) Core.MigrateToV4(c);       // 第 4 版：分類、格式清單
        if (c.Version < 5) Core.MigrateToV5(c);       // 第 5 版：名單可以自己開
        foreach (var l in c.LearnedRules)            // 舊版學到的規則沒有記錄「情況」，用範例算出來
            if (string.IsNullOrEmpty(l.Signature)) { try { l.Signature = Core.SignatureOf(l.ExampleFrom, c) ?? Learned.AnyCase; } catch { l.Signature = Learned.AnyCase; } }
        return c;
    }
    static string MergeDefaultMap(string workMap)
    {
        var map = Core.ParseWorkMap(workMap);
        var sb = new StringBuilder(workMap ?? "");
        foreach (var kv in Core.ParseWorkMap(Settings.DefaultMap))
            if (!map.ContainsKey(kv.Key)) sb.Append('\n').Append(kv.Key).Append('=').Append(kv.Value);
        return sb.ToString();
    }
    static void SaveSettings(Settings c)
    {
        Directory.CreateDirectory(AppDir);
        using (var fs = File.Create(SettingsPath)) new XmlSerializer(typeof(Settings)).Serialize(fs, c);
    }

    // 設定有變：重新計算預覽、稍後存檔
    void Changed()
    {
        if (loading) return;
        RequestRefresh();
        saveTimer.Stop(); saveTimer.Start();
    }

    // ================= 動作 =================
    void Safe(Action a)
    {
        try { a(); }
        catch (Exception ex) { UI.Info(this, "發生錯誤", "發生錯誤：\r\n" + ex.Message); }
    }

    void RequestRefresh() { timer.Stop(); timer.Start(); }

    void AddFiles(IEnumerable<string> list)
    {
        foreach (var p in list)
        {
            if (string.IsNullOrEmpty(p)) continue;
            IEnumerable<string> files;
            if (Directory.Exists(p)) files = Core.FolderFiles(p);
            else if (File.Exists(p)) files = new[] { p };
            else continue;
            foreach (var f in files) if (paths.Add(f)) rows.Add(Core.MakeRow(f));
        }
    }

    bool rowsStale;
    void RefreshAll()
    {
        if (loading) return;
        if (currentPage == PgRename || rows.Count == 0)
        {
            Core.UpdateRows(rows, cfg);
            FillGrid();
            rowsStale = false;
        }
        else rowsStale = true;   // 不在改名頁時先不重算檔案清單，切回改名頁才算，其他頁面就不會卡
        UpdateTest();
        if (currentPage == PgFormat && fmtList.FindForm() != null) { fmtList.Invalidate(); UpdateFormatPreview(); }
        if (currentPage == PgMap) catList.Invalidate();
        if (currentPage == PgList) { listList.Invalidate(); ShowList(); }
    }

    void FillGrid()
    {
        using (Perf.Begin("更新檔案清單（" + rows.Count + " 個）"))
        {
            filling = true;
            int first = grid.FirstDisplayedScrollingRowIndex;
            Redraw(grid, false);
            try
            {
                grid.Rows.Clear();
                var list = new DataGridViewRow[rows.Count];
                for (int k = 0; k < rows.Count; k++)
                {
                    var r = rows[k];
                    var gr = new DataGridViewRow();
                    gr.CreateCells(grid, r.Ok && !r.Excluded, r.OldName, r.NewName, r.Status);
                    gr.Height = grid.RowTemplate.Height;
                    gr.Tag = r;
                    list[k] = gr;
                }
                if (list.Length > 0) grid.Rows.AddRange(list);   // 一次加入；顏色在畫的時候才決定（CellFormatting），換配色不用重建
                try { if (first >= 0 && first < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = first; } catch { }
                grid.ClearSelection();
            }
            finally { Redraw(grid, true); grid.Invalidate(); }
            lblEmpty.Visible = rows.Count == 0;
            filling = false;
            UpdateCount();
        }
    }
    // 檔案清單每一格的顏色：只算畫面上看得到的那幾列
    void GridCellColors(object sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= grid.Rows.Count) return;
        var r = grid.Rows[e.RowIndex].Tag as FileRow; if (r == null) return;
        bool status = grid.Columns[e.ColumnIndex].Name == "Status";
        var st = e.CellStyle;
        if (r.Ok)
        {
            if (r.Manual) st.BackColor = Theme.InfoSoft;
            if (status) st.ForeColor = r.Excluded ? Theme.TextDim : Theme.Success;
        }
        else if (r.Status == Core.StatusSame) st.ForeColor = Theme.TextDim;
        else { st.BackColor = Theme.DangerSoft; if (status) st.ForeColor = Theme.Danger; }
        st.SelectionForeColor = st.ForeColor;
    }

    void UpdateCount()
    {
        int ready = rows.FindAll(r => r.Ok && !r.Excluded).Count;
        int bad = rows.FindAll(r => !r.Ok && r.Status != Core.StatusSame).Count;
        chipTotal.Text = "共 " + rows.Count + " 個";
        chipReady.Text = "將改名 " + ready + " 個";
        chipBad.Text = "有問題 " + bad + " 個"; chipBad.Visible = bad > 0;
        btnRun.Enabled = ready > 0;
        btnRun.Text = ready > 0 ? "執行改名（" + ready + " 個）  →" : "執行改名  →";
        btnRun.Size = btnRun.GetPreferredSize(Size.Empty);
    }

    void RunRename()
    {
        Core.UpdateRows(rows, cfg);
        int n = rows.FindAll(r => r.Ok && !r.Excluded).Count;
        if (n == 0) { FillGrid(); return; }
        if (!UI.Confirm(this, "確認改名", "確定要將 " + n + " 個檔案改名嗎？\r\n改完之後可以按「↶ 上一步」勾選要改回去的檔案。", "改名", "取消")) return;
        ReleasePreviews();
        Core.RenameResult res;
        Cursor = Cursors.WaitCursor;
        try { res = Core.RenameAll(rows, LogDir); } finally { Cursor = Cursors.Default; }
        foreach (var r in rows.FindAll(x => x.Done)) { rows.Remove(r); paths.Remove(r.Path); }
        if (res.Ok > 0 && res.Log.Length > 0) { undoLogs.Add(res.Log); UpdateUndoButton(); }
        RefreshAll();
        string msg = "完成！成功改名 " + res.Ok + " 個檔案。";
        if (res.Fail > 0) msg += "\r\n有 " + res.Fail + " 個失敗（仍留在清單中，請看狀態欄）。";
        msg += "\r\n\r\n按錯了的話，按「↶ 上一步」就能勾選要改回去的檔案。";
        UI.Info(this, "改名完成", msg);
    }

    void UpdateUndoButton()
    {
        btnUndo.Enabled = undoLogs.Count > 0;
        if (undoLogs.Count > 0)
        {
            int n = Core.ReadLog(undoLogs[undoLogs.Count - 1]).Count;
            btnUndo.Text = "↶ 上一步（" + n + " 個）";
            Tip(btnUndo, "打開剛才改名的 " + n + " 個檔案，勾選要改回原本名稱的（Ctrl+Z）" + (undoLogs.Count > 1 ? "\r\n之前還有 " + (undoLogs.Count - 1) + " 次改名，可以在視窗上方切換恢復檔" : ""));
        }
        else btnUndo.Text = "↶ 上一步";
        btnUndo.Size = btnUndo.GetPreferredSize(Size.Empty);
    }

    // 上一步：打開最近一次「執行改名」的恢復檔，勾選要改回去的檔案；改回去的會回到清單裡
    void UndoRename()
    {
        if (undoLogs.Count == 0) return;
        var back = ShowRestoreDialog("上一步：勾選要改回去的檔案", undoLogs[undoLogs.Count - 1]);
        AfterRestore(back, true);
    }

    void RunUndoFromFile()
    {
        var back = ShowRestoreDialog("恢復：載入恢復檔，勾選要改回去的檔案", null);
        AfterRestore(back, false);
    }

    // 改回去之後：更新兩個改名頁的清單、上一步按鈕
    void AfterRestore(List<Core.RestoreItem> back, bool addToRenameList)
    {
        undoLogs.RemoveAll(l => !HasRestorable(l));
        manualUndoLogs.RemoveAll(l => !HasRestorable(l));
        UpdateUndoButton(); UpdateManualUndo();
        if (back.Count == 0) return;
        SyncManualAfterRestore(back);
        if (addToRenameList)
        {
            var files = new List<string>();
            foreach (var it in back) if (File.Exists(it.OldPath)) files.Add(it.OldPath);
            AddFiles(files);
        }
        RefreshAll();
    }

    // ================= 範例學習 =================
    // 傳回 1 = 現在的規則會改成想要的結果；0 = 沒有學（保留舊規則）；-1 = 學不起來
    int LearnOne(string from, string to, bool showResult)
    {
        from = (from ?? "").Trim(); to = (to ?? "").Trim();
        string ext = Path.GetExtension(from);
        if (ext.Length > 1 && ext.Length <= 6 && to.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
        { from = from.Substring(0, from.Length - ext.Length); to = to.Substring(0, to.Length - ext.Length); }

        var plan = Core.PlanLearn(from, to, cfg);
        var res = plan.Res;
        string msg;
        Action<string, LabelRole> show = (text, role) => {
            if (!showResult) return;
            lblLearn.Role = role; lblLearn.ForeColor = lblLearn.RoleColor(); lblLearn.Text = text;
        };
        switch (plan.Action)
        {
            case Core.LearnAction.Failed:
                show("✖ 學不起來：" + res.Error + "\r\n　 可以試試：在「名稱對照」或「名單」把公司或文件名稱加進去，或換一個比較完整的範例。", LabelRole.Danger);
                return -1;
            case Core.LearnAction.AlreadyWorks:
                show("✔ 不用再學：現在的設定本來就會改成「" + to + "」" +
                     (plan.Existing != null ? "（用的是「" + plan.Existing.DocKey + "／" + Core.DescribeSignature(plan.Existing.Signature) + "」這條規則）" : "（用的是檔名格式）"), LabelRole.Success);
                return 1;
            case Core.LearnAction.ReEnable:
            {
                var hit = Core.AffectedBy(cfg, plan.Existing, true);
                if (hit.Count > 0)
                {
                    int ch = AskKeepOld(hit, plan.Existing, from, to, true);
                    if (ch != 1) { show(ch == 0 ? "・保留原本的規則；之前學過的那條維持暫停，沒有刪除。" : "・這次沒有學，規則都沒有變動。", LabelRole.Dim); return 0; }
                    foreach (var h in hit) h.Enabled = false;
                    plan.Existing.Enabled = true;
                    msg = "✔ 已經改用之前學過的那條規則；原本的 " + hit.Count + " 條先暫停使用（沒有刪除，在下面清單可以再勾回來）。";
                    break;
                }
                plan.Existing.Enabled = true;
                msg = "✔ 這條規則之前就學過了，只是暫停使用，已經重新啟用。";
                break;
            }
            case Core.LearnAction.Conflict:
            {
                // 同樣的情況已經有規則：預設保留舊的，絕不直接蓋掉或刪除
                var old = plan.Existing;
                res.Rule.ExactOnly = true;
                int ch = AskKeepOld(new List<Learned> { old }, res.Rule, from, to, false);
                int at = cfg.LearnedRules.IndexOf(old);
                if (ch == 0)
                {
                    res.Rule.Enabled = false; cfg.LearnedRules.Insert(at + 1, res.Rule);
                    show("✔ 原本的規則繼續使用；新的改法也存起來了（目前暫停），之後可以在下面清單勾選要用哪一條。", LabelRole.Success);
                    FillLearnGrid(); Changed(); return 0;
                }
                if (ch != 1) { show("・這次沒有學，原本的規則沒有變動。", LabelRole.Dim); return 0; }
                old.Enabled = false; cfg.LearnedRules.Insert(at + 1, res.Rule);
                msg = "✔ 已經改用新的改法；原本那條先暫停使用（沒有刪除，在下面清單可以再勾回來）。";
                break;
            }
            default:   // NewRule、NewCase：新規則
            {
                // 這個文件已經有學過的規則時，新規則只用在跟這次範例完全一樣的情況，不會去搶舊規則在管的檔案
                bool docHasRules = cfg.LearnedRules.Exists(l => l.DocKey == res.Rule.DocKey);
                res.Rule.ExactOnly = docHasRules;
                var hit = Core.AffectedBy(cfg, res.Rule, false);
                if (hit.Count > 0)
                {
                    int ch = AskKeepOld(hit, res.Rule, from, to, false);
                    if (ch == 0)
                    {
                        res.Rule.Enabled = false; cfg.LearnedRules.Add(res.Rule);
                        show("✔ 原本的規則繼續使用；新的改法也存起來了（目前暫停），之後可以在下面清單勾選要用哪一條。", LabelRole.Success);
                        FillLearnGrid(); Changed(); return 0;
                    }
                    if (ch != 1) { show("・這次沒有學，原本的規則沒有變動。", LabelRole.Dim); return 0; }
                    foreach (var h in hit) h.Enabled = false;
                    cfg.LearnedRules.Add(res.Rule);
                    msg = "✔ 已經改用新的改法；原本的 " + hit.Count + " 條先暫停使用（沒有刪除，在下面清單可以再勾回來）。";
                    break;
                }
                cfg.LearnedRules.Add(res.Rule);   // 加在最後面，舊規則優先
                msg = docHasRules
                    ? "✔ 學會了！「" + res.Rule.DocKey + "」原本的規則都保留不變，新規則只用在「" + Core.DescribeSignature(res.Rule.Signature) + "」的檔案：\r\n　 " + Core.FriendlyTemplate(res.Rule.Template)
                    : "✔ 學會了！以後文件名稱是「" + res.Rule.DocKey + "」的檔案，新檔名會長這樣：\r\n　 " + Core.FriendlyTemplate(res.Rule.Template);
                break;
            }
        }
        if (res.AddedCompany.Length > 0)
        {
            var cl = cfg.Lists.FirstOrDefault(x => x.Kind == NameList.KindCompany);
            if (cl == null) { cl = new NameList { Name = "公司名單", Kind = NameList.KindCompany }; cfg.Lists.Insert(0, cl); }
            if (!cl.Items.Contains(res.AddedCompany)) cl.Items.Add(res.AddedCompany);
            FillListList(cfg.Lists.IndexOf(cl));
            msg += "\r\n　 另外把「" + res.AddedCompany + "」加進了「" + cl.Name + "」名單。";
        }
        show(msg, LabelRole.Success);
        FillLearnGrid(); Changed();
        RefreshAll();
        return 1;
    }

    // 新學的規則會影響已學會的規則時，問使用者；第一個選項（預設）一定是保留舊的。0 = 保留舊的、新的存起來先暫停；1 = 改用新的、舊的暫停；-1 = 不學
    int AskKeepOld(List<Learned> olds, Learned neu, string from, string to, bool reEnable)
    {
        var sb = new StringBuilder();
        sb.Append(reEnable ? "要重新啟用的這條規則，會改變下面這些已學會規則的結果：\r\n\r\n"
                           : "這次學的改法，會改變下面這些已學會規則的結果：\r\n\r\n");
        int n = 0;
        foreach (var o in olds)
        {
            if (++n > 3) { sb.Append("……還有 " + (olds.Count - 3) + " 條\r\n"); break; }
            sb.Append("【已學會】" + o.DocKey + "／" + Core.DescribeSignature(o.Signature) + "：" + Core.FriendlyTemplate(o.Template) + "\r\n　　例：" + o.ExampleFrom + "  →  " + o.ExampleTo + "\r\n");
        }
        sb.Append("\r\n【" + (reEnable ? "要重新啟用的" : "這次的") + "】" + Core.FriendlyTemplate(neu.Template) + "\r\n　　例：" + from + "  →  " + to + "\r\n\r\n");
        sb.Append("不管選哪一個都不會刪除任何規則，之後可以在「已學會的規則」清單自己勾選或刪除。");
        return UI.Choose(this, "和已學會的規則重疊", sb.ToString(),
            reEnable ? "維持原本的（這條繼續暫停）" : "保留原本的，新的也存起來（先暫停）",
            reEnable ? "改用這條（原本的暫停）" : "改用新的（原本的暫停）",
            "取消");
    }

    void LearnFromManual()
    {
        var targets = new List<FileRow>();
        foreach (DataGridViewRow gr in grid.SelectedRows) { var r = (FileRow)gr.Tag; if (r.Manual) targets.Add(r); }
        if (targets.Count == 0) targets = rows.FindAll(r => r.Manual);
        if (targets.Count == 0)
        {
            UI.Info(this, "把手動改的學起來", "清單裡沒有手動修改過的檔名。\r\n先在「新檔名」欄點兩下改成你要的樣子，再按這個按鈕。");
            return;
        }
        int ok = 0; var fails = new List<string>(); var kept = new List<string>();
        foreach (var r in targets)
        {
            int res = LearnOne(r.Stem, r.NewStem, false);
            if (res == 1) { ok++; r.Manual = false; }
            else if (res == 0) kept.Add(r.OldName);
            else fails.Add(r.OldName);
        }
        RefreshAll();
        string msg = "完成 " + ok + " 個（學會新規則，或現有規則本來就會這樣改），可以到「範例學習」頁查看。";
        if (kept.Count > 0) msg += "\r\n\r\n下面這些和已學會的規則重疊，原本的規則繼續使用（新的改法有存起來的話是暫停狀態），維持手動修改：\r\n" + string.Join("\r\n", kept.ToArray());
        if (fails.Count > 0) msg += "\r\n\r\n下面這些看不出規律，維持手動修改：\r\n" + string.Join("\r\n", fails.ToArray());
        UI.Info(this, "把手動改的學起來", msg);
    }

    void CheckEnableOverlap(DataGridViewRow gr)
    {
        var l = (Learned)gr.Tag;
        bool now = gr.Cells["Enabled"].Value is bool && (bool)gr.Cells["Enabled"].Value;
        if (now == l.Enabled) return;
        l.Enabled = now;
        if (l.Enabled)
            foreach (var o in cfg.LearnedRules)
            {
                if (o == l || !o.Enabled || o.DocKey != l.DocKey) continue;
                if (!(o.Signature == l.Signature || (Core.IsAnyCase(o.Signature) && Core.IsAnyCase(l.Signature)))) continue;
                int ch = UI.Choose(this, "規則重複",
                    "「" + l.DocKey + "」在「" + Core.DescribeSignature(l.Signature) + "」已經有另一條規則在使用：\r\n\r\n" +
                    "　正在使用：" + Core.FriendlyTemplate(o.Template) + "\r\n　你勾選的：" + Core.FriendlyTemplate(l.Template) + "\r\n\r\n同一種情況只能用一條，要用哪一條？",
                    "用我勾選的這條", "維持原本那條");
                if (ch == 0) o.Enabled = false; else l.Enabled = false;
                break;
            }
        BeginInvoke(new Action(FillLearnGrid));
    }

    void EditRule(Learned l)
    {
        string exampleSig = Core.SignatureOf(l.ExampleFrom, cfg);
        using (var dlg = new RuleEditor(l, cfg, exampleSig, Font))
        {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var edited = dlg.Result;
            foreach (var o in cfg.LearnedRules)
            {
                if (o == l || !o.Enabled || !edited.Enabled || o.DocKey != edited.DocKey) continue;
                bool overlap = o.Signature == edited.Signature || (Core.IsAnyCase(o.Signature) && Core.IsAnyCase(edited.Signature));
                if (!overlap) continue;
                int ch = UI.Choose(this, "規則重複",
                    "已經有另一條規則也是用在「" + o.DocKey + "」、" + Core.DescribeSignature(o.Signature) + "：\r\n\r\n" +
                    "　另一條：" + Core.FriendlyTemplate(o.Template) + "\r\n　這一條：" + Core.FriendlyTemplate(edited.Template) + "\r\n\r\n同一種情況只能用一條，要怎麼處理？",
                    "用這一條（另一條暫停使用）", "回去再改", "取消");
                if (ch == 0) { o.Enabled = false; break; }
                if (ch == 1) EditRule(l);
                return;
            }
            l.Enabled = edited.Enabled; l.DocKey = edited.DocKey; l.Signature = edited.Signature; l.Template = edited.Template;
            l.ExampleFrom = edited.ExampleFrom; l.ExampleTo = edited.ExampleTo;
            FillLearnGrid(); Changed();
        }
    }

    // ================= 自動更新 =================
    void CheckUpdate(bool manual)
    {
        var bg = new System.ComponentModel.BackgroundWorker();
        UpdateInfo info = null; Exception err = null;
        bg.DoWork += (s, e) => { try { info = Updater.Check(); } catch (Exception ex) { err = ex; } };
        bg.RunWorkerCompleted += (s, e) => {
            if (err != null) { if (manual) UI.Info(this, "檢查更新", "無法檢查更新（可能沒有連上網路）：\r\n" + err.Message); return; }
            if (info == null) { if (manual) UI.Info(this, "檢查更新", "目前已經是最新版本（v" + Updater.CurrentText + "）。"); return; }
            pendingUpdate = info;
            lblUpdate.Text = "有新版本 v" + info.Version.ToString(3) + "（目前 v" + Updater.CurrentText + "）" + (info.Notes.Length > 0 ? "：" + info.Notes : "");
            lblUpdate.MaximumSize = new Size(Width - G.P(320), 0);
            updateBar.Visible = true; UI.Apply(updateBar);
            if (manual) DoUpdate();
        };
        bg.RunWorkerAsync();
    }

    void DoUpdate()
    {
        if (pendingUpdate == null) return;
        if (!UI.Confirm(this, "更新", "要更新到 v" + pendingUpdate.Version.ToString(3) + " 嗎？\r\n\r\n" +
                (pendingUpdate.Notes.Length > 0 ? "更新內容：" + pendingUpdate.Notes + "\r\n\r\n" : "") +
                "程式會自動下載、關閉並重新開啟。你的設定、學到的規則和改名紀錄都會保留。", "更新", "稍後")) return;
        try { SaveSettings(cfg); } catch { }
        btnUpdate.Enabled = false; btnUpdate.Text = "下載中…";
        Cursor = Cursors.WaitCursor;
        string exe = Application.ExecutablePath;
        var info = pendingUpdate;
        var bg = new System.ComponentModel.BackgroundWorker();
        string err = null;
        bg.DoWork += (s, e) => { err = Updater.DownloadAndReplace(info, exe); };
        bg.RunWorkerCompleted += (s, e) => {
            Cursor = Cursors.Default;
            if (err != null) { btnUpdate.Enabled = true; btnUpdate.Text = "立即更新"; UI.Info(this, "更新", err); return; }
            try { Updater.Restart(exe); } catch { }
            Application.Exit();
        };
        bg.RunWorkerAsync();
    }
}

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        try { if (Environment.OSVersion.Version.Major >= 6) SetProcessDPIAware(); } catch { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (s, e) => { WriteCrashLog(e.Exception); MessageBox.Show("發生錯誤：\r\n" + e.Exception.Message, "批量改名工具", MessageBoxButtons.OK, MessageBoxIcon.Error); };
        AppDomain.CurrentDomain.UnhandledException += (s, e) => WriteCrashLog(e.ExceptionObject as Exception);

        // 開啟保護：建立視窗時出錯，顯示原因並可以用預設設定重新開啟，不會完全打不開
        MainForm form = null;
        for (int attempt = 0; attempt < 2 && form == null; attempt++)
        {
            try { form = new MainForm(args); }
            catch (Exception ex)
            {
                string log = WriteCrashLog(ex);
                if (attempt > 0)
                {
                    MessageBox.Show("程式還是開不起來：\r\n" + ex.Message + "\r\n\r\n錯誤紀錄：" + log + "\r\n請把這個檔案傳給開發者。", "批量改名工具", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                var ans = MessageBox.Show("程式開啟時發生錯誤：\r\n" + ex.Message + "\r\n\r\n錯誤紀錄已存到：\r\n" + log +
                    "\r\n\r\n要先把設定備份起來、用預設設定重新開啟嗎？\r\n（原本的設定會存成 settings.備份.xml，不會刪掉）",
                    "批量改名工具", MessageBoxButtons.YesNo, MessageBoxIcon.Error);
                if (ans != DialogResult.Yes) return;
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BatchRename");
                    string cur = Path.Combine(dir, "settings.xml"), bak = Path.Combine(dir, "settings.備份.xml");
                    if (File.Exists(cur)) { if (File.Exists(bak)) File.Delete(bak); File.Move(cur, bak); }
                }
                catch { }
            }
        }
        if (form == null) return;
        StartWatchdog(form);
        Application.Run(form);
    }

    // 開啟看門狗：視窗 40 秒還沒出現，就把程式卡在哪裡記到錯誤紀錄，並告訴使用者（不會再「完全沒反應」卻不知道原因）
    static readonly System.Threading.ManualResetEvent shownSignal = new System.Threading.ManualResetEvent(false);
    static void StartWatchdog(MainForm form)
    {
        form.Shown += (s, e) => shownSignal.Set();
        var ui = System.Threading.Thread.CurrentThread;
        var t = new System.Threading.Thread(() => {
            if (shownSignal.WaitOne(40000)) return;
            string where = "";
            try
            {
#pragma warning disable 618
                ui.Suspend();
                try { where = new System.Diagnostics.StackTrace(ui, false).ToString(); }
                finally { ui.Resume(); }
#pragma warning restore 618
            }
            catch (Exception ex) { where = "（無法取得：" + ex.Message + "）"; }
            string log = WriteCrashLog(new TimeoutException("開啟超過 40 秒視窗還沒出現，程式卡在：\r\n" + where));
            MessageBox.Show("程式開啟太久沒有反應。\r\n\r\n卡住的位置已記錄到：\r\n" + log + "\r\n\r\n請把這個檔案傳給開發者。可以按「確定」後繼續等，或用工作管理員結束「批量改名工具」。",
                "批量改名工具", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
        t.IsBackground = true; t.Start();
    }

    static string WriteCrashLog(Exception ex)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BatchRename");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "錯誤紀錄.txt");
            File.AppendAllText(path, "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  v" + Updater.CurrentText + "  " + Environment.OSVersion + " ====\r\n" + ex + "\r\n\r\n", Encoding.UTF8);
            return path;
        }
        catch { return "（無法寫入錯誤紀錄）"; }
    }
}
