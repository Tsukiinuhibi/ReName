// 批量改名工具 — 手動改名頁
// 以手動改名為主：左邊清單直接打新檔名，右邊預覽目前這一列的檔案（移到哪一列就預覽哪一列）。
// 圖片可以開彈出視窗看大圖；預覽哪些種類的檔案可以自己勾選。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

public partial class MainForm
{
    readonly List<FileRow> mrows = new List<FileRow>();
    readonly HashSet<string> mpaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly List<string> manualUndoLogs = new List<string>();
    DataGridView mgrid;
    Card mgridCard;
    TLabel mEmpty, mprevTitle, mprevInfo, mtypesHint;
    PreviewPane mprev;
    ImageViewer viewer;
    FlowLayoutPanel mtypes;
    FlatBtn mbtnRun, mbtnUndo, mbtnPop, mbtnOpen;
    Chip mchipTotal, mchipChanged, mchipBad, mchipSkip;
    Font mstrike;
    static string MStatus(FileRow r) { return r.Excluded ? "略過（不改名）" : r.Status; }
    readonly Timer mprevTimer = new Timer { Interval = 140 };
    bool mfilling;
    string mshown;   // 目前預覽中的檔案

    Control BuildManualPage()
    {
        var page = Rows(SizeType.Percent, SizeType.AutoSize);

        // ── 上方：加入檔案、工具、預覽類型 ──
        var top = new Card { Dock = DockStyle.Fill };
        var topRows = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize); topRows.AutoSize = true;
        mchipTotal = new Chip("共 0 個", ChipKind.Neutral);
        mchipChanged = new Chip("已修改 0 個", ChipKind.Success);
        mchipBad = new Chip("有問題 0 個", ChipKind.Danger) { Visible = false };
        mchipSkip = new Chip("略過 0 個", ChipKind.Neutral) { Visible = false };
        var bAdd = B("＋ 加入檔案", BtnKind.Primary); var bDir = B("加入資料夾", BtnKind.Outline); bDir.KeepColor = true;
        var bImport = B("匯入資料夾", BtnKind.Outline); bImport.KeepColor = true;
        Tip(bImport, "清單換成只有指定資料夾裡的檔案（原本清單裡的會先移除）");
        Tip(bDir, "把資料夾裡的檔案加進目前的清單（原本的保留）");
        topRows.Controls.Add(CardHeader(new Control[] { L("手動改名", LabelRole.Title), mchipTotal, mchipChanged, mchipSkip, mchipBad }, new Control[] { bImport, bDir, bAdd }), 0, 0);

        var tools = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var tl = Flow();
        var bRemove = B("移除選取", BtnKind.Ghost); var bClear = B("清空清單", BtnKind.Ghost);
        var bAuto = B("帶入自動命名（選取的）", BtnKind.Ghost); var bReset = B("改回原檔名（選取的）", BtnKind.Ghost);
        var bSkip = B("略過／取消略過（選取的）", BtnKind.Ghost);
        tl.Controls.AddRange(new Control[] { bRemove, bClear, bSkip, bAuto, bReset });
        mbtnUndo = B("↶ 上一步", BtnKind.Outline); mbtnUndo.Enabled = false;
        tools.Controls.Add(tl, 0, 0); tools.Controls.Add(mbtnUndo, 1, 0);
        topRows.Controls.Add(tools, 0, 1);

        var typesRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, G.P(4), 0, 0) };
        typesRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); typesRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        typesRow.Controls.Add(new TLabel("預覽類型", LabelRole.Text) { Font = new Font(UI.BaseFont, FontStyle.Bold), Margin = new Padding(G.P(3), G.P(7), G.P(10), 0) }, 0, 0);
        var typesBox = Rows(SizeType.AutoSize, SizeType.AutoSize); typesBox.AutoSize = true;
        mtypes = Flow();
        mtypesHint = new TLabel("加入檔案或資料夾後，這裡會列出有哪些種類的檔案，勾選的才會預覽。", LabelRole.Dim) { MaximumSize = new Size(G.P(760), 0), Margin = new Padding(G.P(3), G.P(7), 0, 0) };
        typesBox.Controls.Add(mtypes, 0, 0); typesBox.Controls.Add(mtypesHint, 0, 1);
        typesRow.Controls.Add(typesBox, 1, 0);
        topRows.Controls.Add(typesRow, 0, 2);
        top.Controls.Add(new ScrollHost(topRows));
        var topSplit = NewTopSplit("manualTop", () => topRows.GetPreferredSize(new Size(Math.Max(G.P(200), top.Width - top.Padding.Horizontal), 0)).Height + top.Padding.Vertical + G.P(4));
        topSplit.Panel1.Controls.Add(top);
        page.Controls.Add(topSplit, 0, 0);

        // ── 中間：左邊清單、右邊預覽 ──
        var mid = NewSplit("manualPreview", Orientation.Vertical, 0.56);
        topSplit.Panel2.Controls.Add(mid);

        mgridCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(G.P(8), G.P(6), G.P(8), G.P(8)) };
        mgrid = NewGrid(true); mgrid.AllowDrop = true;
        mgrid.EditMode = DataGridViewEditMode.EditOnEnter;   // 移到新檔名那一格就能直接打字
        mgrid.Columns.Add(CheckCol("Skip", "略過"));
        mgrid.Columns.Add(TextCol("Old", "原檔名", 30));
        mgrid.Columns.Add(TextCol("New", "新檔名（直接打字修改）", 38, false));
        var extCol = TextCol("Ext", "副檔名", 8); extCol.MinimumWidth = G.P(60);
        mgrid.Columns.Add(extCol);
        mgrid.Columns.Add(TextCol("Status", "狀態", 18));
        mEmpty = new TLabel("把檔案或資料夾拖曳到這裡，或按上方「＋ 加入檔案」", LabelRole.Dim) { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        mgridCard.Controls.Add(mgrid); mgridCard.Controls.Add(mEmpty); mEmpty.BringToFront();
        mid.Panel1.Controls.Add(mgridCard);

        var pcard = new Card { Dock = DockStyle.Fill, Padding = new Padding(G.P(12), G.P(8), G.P(12), G.P(10)) };
        var pr = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent);
        mprevTitle = new TLabel("預覽", LabelRole.Title) { AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, Height = G.P(30), TextAlign = ContentAlignment.MiddleLeft };
        mbtnPop = B("彈出視窗", BtnKind.Ghost); mbtnOpen = B("用預設程式開啟", BtnKind.Ghost);
        mbtnPop.Enabled = mbtnOpen.Enabled = false;
        Tip(mbtnPop, "另外開一個視窗看大圖（可以拉到另一個螢幕）；清單換到哪個檔案，彈出視窗就跟著換");
        var ph = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0) };
        ph.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); ph.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); ph.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ph.Controls.Add(mprevTitle, 0, 0); ph.Controls.Add(mbtnPop, 1, 0); ph.Controls.Add(mbtnOpen, 2, 0);
        pr.Controls.Add(ph, 0, 0);
        mprevInfo = new TLabel("", LabelRole.Dim) { AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, Height = G.P(24) };
        pr.Controls.Add(mprevInfo, 0, 1);
        mprev = new PreviewPane { Dock = DockStyle.Fill, Margin = new Padding(0, G.P(6), 0, 0) };
        pr.Controls.Add(mprev, 0, 2);
        pcard.Controls.Add(pr);
        mid.Panel2.Controls.Add(pcard);

        // ── 下方：恢復、執行 ──
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(G.P(6), G.P(2), G.P(6), 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var bl = Flow();
        var bOld = B("恢復以前的改名…", BtnKind.Ghost); var bLog = B("改名紀錄資料夾", BtnKind.Ghost);
        bl.Controls.AddRange(new Control[] { bOld, bLog });
        mbtnRun = B("執行改名  →", BtnKind.Primary); mbtnRun.Enabled = false;
        mbtnRun.Font = new Font(UI.BaseFont.FontFamily, 11f, FontStyle.Bold);
        bottom.Controls.Add(bl, 0, 0); bottom.Controls.Add(mbtnRun, 1, 0);
        page.Controls.Add(bottom, 0, 1);

        // ── 事件 ──
        bAdd.Click += (s, e) => {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "選擇要改名的檔案（可按 Ctrl 或 Shift 多選）", Filter = "所有檔案 (*.*)|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) Safe(() => AddManualFiles(d.FileNames));
        };
        bDir.Click += (s, e) => {
            var dirs = FolderPicker.Pick(this, "選擇資料夾（可以按 Ctrl 多選；會加入資料夾裡的所有檔案，不含子資料夾）");
            if (dirs != null) Safe(() => AddManualFiles(dirs));
        };
        bImport.Click += (s, e) => {
            var dirs = FolderPicker.Pick(this, "匯入資料夾（清單會換成只有這個資料夾裡的檔案，不含子資料夾）", false);
            if (dirs == null) return;
            Safe(() => {
                mgrid.EndEdit();
                int changed = mrows.Count(r => r.NewStem != r.Stem);
                if (changed > 0 && !UI.Confirm(this, "匯入資料夾", "清單裡有 " + changed + " 個已經打好新檔名、還沒改名的檔案，匯入後會從清單移除（檔案本身不受影響）。要繼續嗎？", "匯入", "取消")) return;
                mrows.Clear(); mpaths.Clear(); mshown = null;
                AddManualFiles(dirs);
            });
        };
        bSkip.Click += (s, e) => Safe(() => {
            mgrid.EndEdit();
            var sel = SelectedManualRows(); if (sel.Count == 0) return;
            bool all = sel.All(r => r.Excluded);
            foreach (var r in sel) r.Excluded = !all;
            ManualChanged(false);
        });
        bRemove.Click += (s, e) => Safe(() => {
            mgrid.EndEdit();
            foreach (var r in SelectedManualRows()) { mrows.Remove(r); mpaths.Remove(r.Path); }
            ManualChanged(true);
        });
        bClear.Click += (s, e) => Safe(() => {
            if (mrows.Count > 0 && !UI.Confirm(this, "清空清單", "要把清單裡的 " + mrows.Count + " 個檔案都移除嗎？（只是從清單移除，不會刪除檔案）", "清空", "取消")) return;
            mrows.Clear(); mpaths.Clear(); ManualChanged(true);
        });
        bAuto.Click += (s, e) => Safe(() => {
            mgrid.EndEdit();
            var sel = SelectedManualRows(); if (sel.Count == 0) { UI.Info(this, "帶入自動命名", "請先在清單選取要帶入的檔案（可以按 Ctrl 或 Shift 多選）。"); return; }
            var map = Core.BuildMap(cfg); int ok = 0, bad = 0;
            foreach (var r in sel)
            {
                var res = Core.Process(r.Stem, cfg, map);
                if (res.Ok) { r.NewStem = res.Final; r.Manual = r.NewStem != r.Stem; ok++; } else bad++;
            }
            ManualChanged(false);
            if (bad > 0) UI.Info(this, "帶入自動命名", "已帶入 " + ok + " 個；有 " + bad + " 個辨識不出來，維持原本的名稱。");
        });
        bReset.Click += (s, e) => Safe(() => {
            mgrid.EndEdit();
            foreach (var r in SelectedManualRows()) { r.NewStem = r.Stem; r.Manual = false; }
            ManualChanged(false);
        });
        mbtnUndo.Click += (s, e) => Safe(ManualUndo);
        bOld.Click += (s, e) => Safe(() => AfterRestore(ShowRestoreDialog("恢復：載入恢復檔，勾選要改回去的檔案", null), false));
        bLog.Click += (s, e) => Safe(() => { Directory.CreateDirectory(LogDir); System.Diagnostics.Process.Start("explorer.exe", "\"" + LogDir + "\""); });
        mbtnRun.Click += (s, e) => Safe(RunManualRename);
        mbtnOpen.Click += (s, e) => Safe(() => { var r = CurrentManualRow(); if (r != null && File.Exists(r.Path)) System.Diagnostics.Process.Start(r.Path); });
        mbtnPop.Click += (s, e) => Safe(ToggleViewer);

        mgrid.CellFormatting += ManualCellColors;
        mgrid.CurrentCellDirtyStateChanged += (s, e) => {
            if (mgrid.IsCurrentCellDirty && mgrid.CurrentCell is DataGridViewCheckBoxCell) mgrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        mgrid.CellValueChanged += (s, e) => {
            if (mfilling || e.RowIndex < 0) return;
            if (mgrid.Columns[e.ColumnIndex].Name == "Skip")
            {
                var sr = (FileRow)mgrid.Rows[e.RowIndex].Tag;
                var v = mgrid.Rows[e.RowIndex].Cells["Skip"].Value;
                sr.Excluded = v is bool && (bool)v;
                ManualValidate(); mgrid.InvalidateRow(e.RowIndex);
                return;
            }
            if (mgrid.Columns[e.ColumnIndex].Name != "New") return;
            var r = (FileRow)mgrid.Rows[e.RowIndex].Tag;
            r.NewStem = CleanStem((mgrid.Rows[e.RowIndex].Cells["New"].Value as string) ?? "", r.Ext);
            r.Manual = r.NewStem != r.Stem;
            if (!string.Equals(mgrid.Rows[e.RowIndex].Cells["New"].Value as string, r.NewStem)) { mfilling = true; mgrid.Rows[e.RowIndex].Cells["New"].Value = r.NewStem; mfilling = false; }
            ManualValidate();
        };
        mgrid.CurrentCellChanged += (s, e) => SchedulePreview();
        mgrid.SelectionChanged += (s, e) => SchedulePreview();
        mgrid.EditingControlShowing += (s, e) => {
            var tb = e.Control as TextBox; if (tb == null) return;
            tb.BackColor = Theme.Input; tb.ForeColor = Theme.Text;
        };
        mgrid.KeyDown += (s, e) => {
            if (e.KeyCode == Keys.Delete && !mgrid.IsCurrentCellInEditMode) { bRemove.PerformClick(); e.Handled = true; }
        };
        mprevTimer.Tick += (s, e) => { mprevTimer.Stop(); Safe(ShowCurrentPreview); };
        mfocusTimer.Tick += (s, e) => { if (++mfocusTries >= 3) mfocusTimer.Stop(); Safe(RefocusList); };
        mgrid.Enter += (s, e) => mlistFocus = true;
        mgrid.Leave += (s, e) => {
            // 焦點跑到預覽區（多半是預覽程式搶的）不算離開；跑到其他按鈕、輸入框才算
            BeginInvoke(new Action(() => { if (!mgrid.ContainsFocus && ActiveControl != null && !mprev.ContainsFocus && ActiveControl.FindForm() == this && ActiveControl != mprev) mlistFocus = false; }));
        };
        mprev.UserClicked += (s, e) => mlistFocus = false;   // 自己點了預覽區，就讓它保有焦點

        UpdateManualCount();
        return page;
    }

    // ---------- 清單 ----------
    void AddManualFiles(IEnumerable<string> list)
    {
        int before = mrows.Count;
        foreach (var p in list)
        {
            if (string.IsNullOrEmpty(p)) continue;
            IEnumerable<string> files;
            if (Directory.Exists(p)) files = Core.FolderFiles(p);
            else if (File.Exists(p)) files = new[] { p };
            else continue;
            foreach (var f in files)
            {
                if (!mpaths.Add(f)) continue;
                var r = Core.MakeRow(f);
                r.NewStem = r.Stem; r.Manual = false; r.ParseError = "";
                mrows.Add(r);
            }
        }
        ManualChanged(true);
        if (before == 0 && mrows.Count > 0 && mgrid.Rows.Count > 0)
        {
            try { mgrid.CurrentCell = mgrid.Rows[0].Cells["New"]; } catch { }
        }
        // 加入檔案後鍵盤直接可以用：上下鍵換檔案、直接打字改名
        if (mgrid.Rows.Count > 0 && currentPage == PgManual) { mlistFocus = true; BeginInvoke(new Action(() => { mgrid.Focus(); })); }
    }

    List<FileRow> SelectedManualRows()
    {
        var list = new List<FileRow>();
        foreach (DataGridViewRow gr in mgrid.SelectedRows) list.Add((FileRow)gr.Tag);
        if (list.Count == 0 && mgrid.CurrentRow != null) list.Add((FileRow)mgrid.CurrentRow.Tag);
        return list;
    }
    FileRow CurrentManualRow() { return mgrid.CurrentRow != null ? mgrid.CurrentRow.Tag as FileRow : null; }

    // 使用者打的新檔名：去掉前後空白、結尾的句點，重複打的副檔名也去掉
    static string CleanStem(string v, string ext)
    {
        v = (v ?? "").Trim();
        if (ext.Length > 0 && v.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && v.Length > ext.Length) v = v.Substring(0, v.Length - ext.Length);
        return v.TrimEnd('.', ' ');
    }

    void ManualChanged(bool rebuildTypes)
    {
        Core.ValidateRows(mrows);
        FillManualGrid();
        if (rebuildTypes) BuildPreviewTypes();
        SchedulePreview();
    }

    void ManualValidate()
    {
        Core.ValidateRows(mrows);
        mfilling = true;
        foreach (DataGridViewRow gr in mgrid.Rows)
        {
            var r = (FileRow)gr.Tag;
            if (!Equals(gr.Cells["Status"].Value, MStatus(r))) gr.Cells["Status"].Value = MStatus(r);
            if (!Equals(gr.Cells["Skip"].Value, r.Excluded)) gr.Cells["Skip"].Value = r.Excluded;
        }
        mfilling = false;
        mgrid.Invalidate();
        UpdateManualCount();
    }

    void FillManualGrid()
    {
        mfilling = true;
        var cur = CurrentManualRow(); int col = mgrid.CurrentCell != null ? mgrid.CurrentCell.ColumnIndex : mgrid.Columns["New"].Index;
        int first = mgrid.FirstDisplayedScrollingRowIndex;
        Redraw(mgrid, false);
        try
        {
            mgrid.Rows.Clear();
            var list = new DataGridViewRow[mrows.Count];
            for (int k = 0; k < mrows.Count; k++)
            {
                var r = mrows[k];
                var gr = new DataGridViewRow();
                gr.CreateCells(mgrid, r.Excluded, r.OldName, r.NewStem, r.Ext, MStatus(r));
                gr.Height = mgrid.RowTemplate.Height; gr.Tag = r;
                list[k] = gr;
            }
            if (list.Length > 0) mgrid.Rows.AddRange(list);
            try { if (first >= 0 && first < mgrid.Rows.Count) mgrid.FirstDisplayedScrollingRowIndex = first; } catch { }
            int at = cur != null ? mrows.IndexOf(cur) : -1;
            if (at >= 0) { try { mgrid.CurrentCell = mgrid.Rows[at].Cells[col]; } catch { } }
        }
        finally { Redraw(mgrid, true); mgrid.Invalidate(); }
        mEmpty.Visible = mrows.Count == 0;
        mfilling = false;
        UpdateManualCount();
    }

    void ManualCellColors(object sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= mgrid.Rows.Count) return;
        var r = mgrid.Rows[e.RowIndex].Tag as FileRow; if (r == null) return;
        string col = mgrid.Columns[e.ColumnIndex].Name;
        var st = e.CellStyle;
        if (r.Excluded)   // 略過的整列變淡
        {
            st.ForeColor = Theme.TextDim; st.SelectionForeColor = Theme.TextDim;
            if (col == "New" || col == "Old") st.Font = mstrike ?? (mstrike = new Font(mgrid.Font, FontStyle.Strikeout));
            return;
        }
        bool changed = r.NewStem != r.Stem;
        if (col == "New" && changed) { st.BackColor = Theme.InfoSoft; st.SelectionBackColor = Theme.Mix(Theme.AccentSoft, Theme.Info, 0.25); }
        if (col == "Old" || col == "Ext") st.ForeColor = Theme.TextDim;
        if (col == "Status")
        {
            if (r.Ok) st.ForeColor = Theme.Success;
            else if (r.Status == Core.StatusSame) st.ForeColor = Theme.TextDim;
            else { st.ForeColor = Theme.Danger; st.BackColor = Theme.DangerSoft; }
        }
        st.SelectionForeColor = st.ForeColor.IsEmpty ? Theme.Text : st.ForeColor;
    }

    void UpdateManualCount()
    {
        int ok = mrows.Count(r => r.Ok && !r.Excluded), bad = mrows.Count(r => !r.Excluded && !r.Ok && r.Status != Core.StatusSame && r.NewStem != r.Stem);
        int skip = mrows.Count(r => r.Excluded);
        mchipSkip.Text = "略過 " + skip + " 個"; mchipSkip.Visible = skip > 0;
        mchipTotal.Text = "共 " + mrows.Count + " 個";
        mchipChanged.Text = "已修改 " + mrows.Count(r => r.NewStem != r.Stem) + " 個";
        mchipBad.Text = "有問題 " + bad + " 個"; mchipBad.Visible = bad > 0;
        foreach (var c in new[] { mchipTotal, mchipChanged, mchipSkip, mchipBad }) c.Size = c.GetPreferredSize(Size.Empty);
        mbtnRun.Enabled = ok > 0;
        mbtnRun.Text = ok > 0 ? "執行改名（" + ok + " 個）  →" : "執行改名  →";
        mbtnRun.Size = mbtnRun.GetPreferredSize(Size.Empty);
    }

    // ---------- 預覽類型（讀完資料夾後列出來勾選） ----------
    void BuildPreviewTypes()
    {
        var groups = mrows.GroupBy(r => (r.Ext ?? "").ToLowerInvariant()).Select(g => new { Ext = g.Key, N = g.Count() })
                          .OrderByDescending(x => x.N).ThenBy(x => x.Ext).ToList();
        mtypes.SuspendLayout();
        foreach (Control c in mtypes.Controls) c.Dispose();
        mtypes.Controls.Clear();
        foreach (var g in groups)
        {
            string ext = g.Ext;
            string label = (ext.Length == 0 ? "（沒有副檔名）" : ext.TrimStart('.').ToUpperInvariant()) + "　" + g.N + " 個・" + PreviewKinds.Describe(ext);
            var cb = new TCheck(label, !cfg.PreviewOff.Contains(ext)) { Margin = new Padding(G.P(3), G.P(4), G.P(14), G.P(2)) };
            cb.CheckedChanged += (s, e) => {
                if (cb.Checked) cfg.PreviewOff.Remove(ext); else if (!cfg.PreviewOff.Contains(ext)) cfg.PreviewOff.Add(ext);
                saveTimer.Stop(); saveTimer.Start();
                mshown = null; SchedulePreview();
            };
            mtypes.Controls.Add(cb);
        }
        mtypes.ResumeLayout();
        UI.Apply(mtypes, Theme.Card);
        RefitTopSplit("manualTop");   // 沒自己拉過高度的話，上方區塊跟著內容長高，勾選框不會被擠到看不到
        mtypesHint.Text = groups.Count == 0 ? "加入檔案或資料夾後，這裡會列出有哪些種類的檔案，勾選的才會預覽。"
                                            : "勾選要預覽的檔案種類（會記住）。「只有縮圖」表示 Windows 沒有這種檔案的預覽程式，會改顯示縮圖或圖示。";
    }

    void RefitTopSplit(string key)
    {
        if (cfg.Layout.Exists(l => l.StartsWith(key + "="))) return;
        foreach (var sp in splits)
        {
            if (sp.Key != key || !topPx.ContainsKey(sp) || !sp.Visible) continue;
            int want = 0; try { want = topPx[sp](); } catch { }
            int max = sp.Height - sp.Min2 - sp.SplitterWidth;
            if (want > 0 && max > sp.Min1) { bool was = splitsReady; splitsReady = false; try { sp.SplitterDistance = Math.Max(sp.Min1, Math.Min(want, max)); } catch { } splitsReady = was; }
        }
    }

    // ---------- 預覽 ----------
    void SchedulePreview()
    {
        if (mgrid == null || currentPage != PgManual && viewer == null) return;
        mprevTimer.Stop(); mprevTimer.Start();   // 快速按上下鍵時，停下來才載入
    }

    void ShowCurrentPreview()
    {
        var r = CurrentManualRow();
        string path = r != null ? r.Path : null;
        if (path == mshown && path != null) return;
        mshown = path;
        mbtnOpen.Enabled = r != null;
        if (r == null)
        {
            mprevTitle.Text = "預覽"; mprevInfo.Text = "";
            mprev.Message(mrows.Count == 0 ? "加入檔案後，在左邊選一個檔案，這裡就會顯示預覽。" : "在左邊選一個檔案，這裡就會顯示預覽。");
            mbtnPop.Enabled = viewer != null;
            return;
        }
        mprevTitle.Text = r.OldName;
        try
        {
            var fi = new FileInfo(r.Path);
            mprevInfo.Text = fi.Exists ? SizeText(fi.Length) + "　·　修改日期 " + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm") + "　·　" + r.Dir : "找不到檔案";
        }
        catch { mprevInfo.Text = r.Dir; }
        bool isImage = PreviewKinds.IsImage(r.Ext);
        mbtnPop.Enabled = isImage || viewer != null;
        string ext = (r.Ext ?? "").ToLowerInvariant();
        if (cfg.PreviewOff.Contains(ext))
            mprev.Message("「" + (ext.Length == 0 ? "沒有副檔名" : ext) + "」的檔案沒有勾選預覽。\r\n在上方「預覽類型」勾選就會顯示。");
        else
        {
            bool listHadFocus = mgrid.ContainsFocus || mlistFocus;
            Cursor = Cursors.WaitCursor;
            try { mprev.ShowFile(r.Path); } finally { Cursor = Cursors.Default; }
            if (listHadFocus) KeepListFocus();
        }
        if (viewer != null && !viewer.IsDisposed) viewer.ShowPath(r.Path);
    }

    // Windows 的預覽程式（PDF、Office…）載入時常會把鍵盤焦點搶走，導致上下鍵沒反應：搶走的話拿回來給清單
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetFocus();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    bool mlistFocus;   // 使用者正在清單裡操作（還沒點到別的地方）
    readonly Timer mfocusTimer = new Timer { Interval = 250 };
    int mfocusTries;
    void KeepListFocus()
    {
        RefocusList();
        mfocusTries = 0; mfocusTimer.Stop(); mfocusTimer.Start();   // 有些預覽程式晚一點才搶焦點，再補兩次
    }
    void RefocusList()
    {
        if (!mlistFocus || currentPage != PgManual || mgrid.ContainsFocus) return;
        bool winOnTop = !PreviewKinds.IsWindows || GetForegroundWindow() == Handle;
        if (!winOnTop) return;   // 使用者切到別的程式了，就不要搶回來
        var fc = PreviewKinds.IsWindows ? Control.FromChildHandle(GetFocus()) : ActiveControl;
        if (fc != null && !mprev.ContainsFocus && fc != mprev) return;   // 焦點在本程式其他地方（使用者自己點的），不動
        var cell = mgrid.CurrentCell;
        mgrid.Focus();
        if (cell != null && mgrid.Columns[cell.ColumnIndex].Name == "New" && !mgrid.IsCurrentCellInEditMode) mgrid.BeginEdit(true);
    }

    static string SizeText(long b)
    {
        if (b < 1024) return b + " B";
        if (b < 1024 * 1024) return (b / 1024.0).ToString("0.#") + " KB";
        if (b < 1024L * 1024 * 1024) return (b / 1024.0 / 1024).ToString("0.#") + " MB";
        return (b / 1024.0 / 1024 / 1024).ToString("0.##") + " GB";
    }

    void ToggleViewer()
    {
        if (viewer != null && !viewer.IsDisposed) { viewer.Close(); return; }
        viewer = new ImageViewer();
        var b = LayoutRect("viewer");
        if (b.Width > G.P(200) && Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(b))) viewer.Bounds = b;
        else
        {
            var wa = Screen.FromControl(this).WorkingArea;
            viewer.Size = new Size(Math.Min(G.P(900), wa.Width), Math.Min(G.P(700), wa.Height));
            viewer.Location = new Point(Math.Max(wa.Left, Math.Min(Right - G.P(40), wa.Right - viewer.Width)), Math.Max(wa.Top, Top + G.P(60)));
        }
        viewer.Navigate += d => Safe(() => MoveManualRow(d));
        viewer.FormClosed += (s, e) => {
            if (viewer != null && viewer.WindowState == FormWindowState.Normal) SetLayoutRect("viewer", viewer.Bounds);
            viewer = null; mbtnPop.Text = "彈出視窗"; mbtnPop.Size = mbtnPop.GetPreferredSize(Size.Empty);
            var r = CurrentManualRow(); mbtnPop.Enabled = r != null && PreviewKinds.IsImage(r.Ext);
        };
        viewer.Move += (s, e) => { if (viewer.WindowState == FormWindowState.Normal) SetLayoutRect("viewer", viewer.Bounds); };
        viewer.Resize += (s, e) => { if (viewer.WindowState == FormWindowState.Normal) SetLayoutRect("viewer", viewer.Bounds); };
        var cur = CurrentManualRow();
        viewer.ShowPath(cur != null ? cur.Path : null);
        viewer.Show(this);
        mbtnPop.Text = "關閉彈出視窗"; mbtnPop.Size = mbtnPop.GetPreferredSize(Size.Empty);
    }

    void MoveManualRow(int d)
    {
        if (mgrid.Rows.Count == 0) return;
        mgrid.EndEdit();
        int i = mgrid.CurrentRow != null ? mgrid.CurrentRow.Index : 0;
        int j = Math.Max(0, Math.Min(mgrid.Rows.Count - 1, i + d));
        if (j == i) return;
        int col = mgrid.CurrentCell != null ? mgrid.CurrentCell.ColumnIndex : mgrid.Columns["New"].Index;
        mgrid.CurrentCell = mgrid.Rows[j].Cells[col];
        mgrid.Rows[j].Selected = true;
    }

    // 改名、恢復之前一定要先放開預覽中的檔案
    void ReleasePreviews()
    {
        mprevTimer.Stop();
        if (mprev != null) mprev.Message("改名中…");
        mshown = null;
    }

    Rectangle LayoutRect(string key)
    {
        foreach (var l in cfg.Layout)
            if (l.StartsWith(key + "=")) {
                var p = l.Substring(key.Length + 1).Split(',');
                int x, y, w, h;
                if (p.Length == 4 && int.TryParse(p[0], out x) && int.TryParse(p[1], out y) && int.TryParse(p[2], out w) && int.TryParse(p[3], out h)) return new Rectangle(x, y, w, h);
            }
        return Rectangle.Empty;
    }
    void SetLayoutRect(string key, Rectangle r)
    {
        cfg.Layout.RemoveAll(l => l.StartsWith(key + "="));
        cfg.Layout.Add(key + "=" + r.X + "," + r.Y + "," + r.Width + "," + r.Height);
    }

    // ---------- 執行改名、上一步 ----------
    void RunManualRename()
    {
        mgrid.EndEdit();
        Core.ValidateRows(mrows);
        int n = mrows.Count(r => r.Ok && !r.Excluded);
        if (n == 0) { FillManualGrid(); return; }
        if (!UI.Confirm(this, "確認改名", "確定要將 " + n + " 個檔案改名嗎？\r\n改完之後可以按「↶ 上一步」勾選要改回去的檔案。", "改名", "取消")) return;
        ReleasePreviews();
        Core.RenameResult res;
        Cursor = Cursors.WaitCursor;
        try { res = Core.RenameAll(mrows, LogDir); } finally { Cursor = Cursors.Default; }
        // 改好的檔案留在清單裡，換成新名稱，可以繼續改
        foreach (var r in mrows.Where(x => x.Done).ToList())
        {
            mpaths.Remove(r.Path);
            r.Path = Path.Combine(r.Dir, r.NewName); r.Stem = r.NewStem;
            r.Manual = false; r.Done = false;
            mpaths.Add(r.Path);
        }
        if (res.Ok > 0 && res.Log.Length > 0) { manualUndoLogs.Add(res.Log); UpdateManualUndo(); }
        ManualChanged(false);
        string msg = "完成！成功改名 " + res.Ok + " 個檔案（清單裡已經換成新名稱）。";
        if (res.Fail > 0) msg += "\r\n有 " + res.Fail + " 個失敗，請看狀態欄。";
        msg += "\r\n\r\n按錯了的話，按「↶ 上一步」可以勾選要改回去的檔案。";
        UI.Info(this, "改名完成", msg);
    }

    void ManualUndo()
    {
        if (manualUndoLogs.Count == 0) return;
        AfterRestore(ShowRestoreDialog("上一步：勾選要改回去的檔案", manualUndoLogs[manualUndoLogs.Count - 1]), false);
    }

    void UpdateManualUndo()
    {
        if (mbtnUndo == null) return;
        mbtnUndo.Enabled = manualUndoLogs.Count > 0;
        if (manualUndoLogs.Count > 0)
        {
            int n = 0; try { n = Core.ReadLog(manualUndoLogs[manualUndoLogs.Count - 1]).Count; } catch { }
            mbtnUndo.Text = "↶ 上一步（" + n + " 個）";
            Tip(mbtnUndo, "打開剛才改名的 " + n + " 個檔案，勾選要改回原本名稱的（Ctrl+Z）");
        }
        else mbtnUndo.Text = "↶ 上一步";
        mbtnUndo.Size = mbtnUndo.GetPreferredSize(Size.Empty);
    }

    // 恢復之後：手動改名清單裡的檔案換回原本的名稱
    void SyncManualAfterRestore(List<Core.RestoreItem> back)
    {
        bool any = false;
        foreach (var it in back)
        {
            var r = mrows.FirstOrDefault(x => string.Equals(x.Path, it.NewPath, StringComparison.OrdinalIgnoreCase));
            if (r == null) continue;
            mpaths.Remove(r.Path);
            r.Path = it.OldPath; r.Dir = Path.GetDirectoryName(it.OldPath);
            r.Stem = Path.GetFileNameWithoutExtension(it.OldPath); r.Ext = Path.GetExtension(it.OldPath);
            r.NewStem = r.Stem; r.Manual = false;
            mpaths.Add(r.Path); any = true;
        }
        if (any) { mshown = null; ManualChanged(false); }
    }

    bool mdropOn;
    void ManualDropHighlight(bool on)
    {
        if (on == mdropOn || mgridCard == null) return;
        mdropOn = on;
        mgridCard.AccentStrip = on;
        mEmpty.Text = on ? "放開滑鼠，就會把檔案加入手動改名清單" : "把檔案或資料夾拖曳到這裡，或按上方「＋ 加入檔案」";
        mEmpty.Visible = on || mrows.Count == 0;
        if (on) mEmpty.BringToFront();
        mgridCard.Invalidate(true);
    }
}
