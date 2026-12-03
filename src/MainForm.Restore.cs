// 批量改名工具 — 恢復（整個程式共用）
// 載入恢復檔（改名紀錄），列出裡面每一個檔案，勾選要改回原本名稱的那些再恢復。
// 「上一步」、「還原以前的改名…」、手動改名頁的恢復都用這個視窗。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

public partial class MainForm
{
    // 傳回這次改回去的檔案（原本路徑, 改名後路徑）
    List<Core.RestoreItem> ShowRestoreDialog(string title, string startLog)
    {
        var restored = new List<Core.RestoreItem>();
        var f = UI.NewDialog(this, title);
        f.AutoSize = false;
        f.Size = new Size(G.P(980), G.P(620));
        f.MinimumSize = new Size(G.P(640), G.P(400));

        var root = Rows(SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);

        // 恢復檔選擇
        var logs = Core.ListLogs(LogDir);
        if (!string.IsNullOrEmpty(startLog) && !logs.Exists(x => string.Equals(x, startLog, StringComparison.OrdinalIgnoreCase))) logs.Insert(0, startLog);
        var pick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, G.P(4), G.P(8), 0) };
        var bLoad = B("載入其他恢復檔…", BtnKind.Outline);
        var bFolder = B("紀錄資料夾", BtnKind.Ghost);
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = new Padding(0, 0, 0, G.P(4)) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new TLabel("恢復檔", LabelRole.Title) { Margin = new Padding(0, G.P(8), G.P(10), 0) }, 0, 0);
        top.Controls.Add(pick, 1, 0); top.Controls.Add(bLoad, 2, 0); top.Controls.Add(bFolder, 3, 0);
        root.Controls.Add(top, 0, 0);

        var info = new TLabel("勾選要改回原本名稱的檔案，再按右下角「恢復勾選的」。不能改回去的會顯示原因。", LabelRole.Dim) { MaximumSize = new Size(G.P(900), 0) };
        var chips = Flow(); chips.WrapContents = false;
        var chipCan = new Chip("", ChipKind.Accent); var chipOther = new Chip("", ChipKind.Neutral);
        chips.Controls.AddRange(new Control[] { chipCan, chipOther });
        var mid = Rows(SizeType.AutoSize, SizeType.AutoSize); mid.AutoSize = true;
        mid.Controls.Add(chips, 0, 0); mid.Controls.Add(info, 0, 1);
        root.Controls.Add(mid, 0, 1);

        var g = NewGrid(true);
        g.Columns.Add(CheckCol("Do", "改回"));
        g.Columns.Add(TextCol("Now", "現在的檔名", 34));
        g.Columns.Add(TextCol("Back", "改回成", 34));
        g.Columns.Add(TextCol("State", "狀態", 22));
        g.Columns.Add(TextCol("Dir", "資料夾", 22));
        g.Margin = new Padding(0, G.P(6), 0, G.P(6));
        root.Controls.Add(g, 0, 2);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var bl = Flow(); var br = Flow(true); br.WrapContents = false;
        var bAll = B("全選可改回的", BtnKind.Ghost); var bNone = B("全部取消", BtnKind.Ghost); var bSel = B("只勾選取的列", BtnKind.Ghost);
        bl.Controls.AddRange(new Control[] { bAll, bNone, bSel });
        var bClose = B("關閉", BtnKind.Soft); var bDo = B("恢復勾選的", BtnKind.Primary);
        br.Controls.Add(bClose); br.Controls.Add(bDo);
        bottom.Controls.Add(bl, 0, 0); bottom.Controls.Add(br, 1, 0);
        root.Controls.Add(bottom, 0, 3);
        f.Controls.Add(root);

        List<Core.RestoreItem> items = new List<Core.RestoreItem>();
        string curLog = null;
        bool fillingGrid = false;

        Action count = () => {
            int can = 0, ticked = 0;
            foreach (DataGridViewRow r in g.Rows)
            {
                var it = (Core.RestoreItem)r.Tag;
                if (it.CanRestore) can++;
                if (it.CanRestore && r.Cells["Do"].Value is bool && (bool)r.Cells["Do"].Value) ticked++;
            }
            chipCan.Text = "可改回 " + can + " 個";
            chipOther.Text = "共 " + items.Count + " 個";
            chipCan.Size = chipCan.GetPreferredSize(Size.Empty); chipOther.Size = chipOther.GetPreferredSize(Size.Empty);
            bDo.Text = ticked > 0 ? "恢復勾選的（" + ticked + " 個）" : "恢復勾選的";
            bDo.Enabled = ticked > 0;
            bDo.Size = bDo.GetPreferredSize(Size.Empty);
        };
        Action<bool> fill = keepTicks => {
            var ticks = new HashSet<Core.RestoreItem>();
            if (keepTicks) foreach (DataGridViewRow r in g.Rows) if (r.Cells["Do"].Value is bool && (bool)r.Cells["Do"].Value) ticks.Add((Core.RestoreItem)r.Tag);
            fillingGrid = true;
            g.Rows.Clear();
            foreach (var it in items)
            {
                int i = g.Rows.Add(keepTicks ? ticks.Contains(it) && it.CanRestore : it.CanRestore, it.NewName, it.OldName, it.State, it.Dir);
                var row = g.Rows[i]; row.Tag = it;
                row.Cells["Do"].ReadOnly = !it.CanRestore;
                if (!it.CanRestore) row.DefaultCellStyle.ForeColor = Theme.TextDim;
                else row.Cells["State"].Style.ForeColor = Theme.Success;
                if (it.Done) row.Cells["State"].Style.ForeColor = Theme.Info;
            }
            fillingGrid = false;
            count();
        };
        Action<string> load = path => {
            curLog = path;
            items = File.Exists(path) ? Core.ReadRestore(path) : new List<Core.RestoreItem>();
            // 最後一筆先改，畫面上照改名順序排
            fill(false);
            info.Text = items.Count == 0 ? "這份恢復檔裡沒有任何檔案。" : "勾選要改回原本名稱的檔案，再按右下角「恢復勾選的」。不能改回去的會顯示原因（已經改回去過的會顯示「已經是原本的名稱」）。";
        };
        Func<string, string> logLabel = path => {
            string n = Path.GetFileNameWithoutExtension(path);
            DateTime t;
            string when = n.StartsWith("改名紀錄_") && DateTime.TryParseExact(n.Substring(5), "yyyyMMdd_HHmmss", null, System.Globalization.DateTimeStyles.None, out t)
                ? t.ToString("yyyy-MM-dd HH:mm:ss") : n;
            int cnt = 0; try { cnt = Core.ReadLog(path).Count; } catch { }
            return when + "　（" + cnt + " 個檔案）" + (string.Equals(Path.GetDirectoryName(path), LogDir, StringComparison.OrdinalIgnoreCase) ? "" : "　" + path);
        };
        Action fillPick = () => {
            pick.Items.Clear();
            foreach (var l in logs) pick.Items.Add(logLabel(l));
        };
        fillPick();
        pick.SelectedIndexChanged += (s, e) => { if (pick.SelectedIndex >= 0) Safe(() => load(logs[pick.SelectedIndex])); };

        bLoad.Click += (s, e) => Safe(() => {
            using (var d = new OpenFileDialog { Title = "選擇恢復檔（改名紀錄）", Filter = "改名紀錄 (*.csv)|*.csv|所有檔案 (*.*)|*.*" })
            {
                if (Directory.Exists(LogDir)) d.InitialDirectory = LogDir;
                if (d.ShowDialog(f) != DialogResult.OK) return;
                int at = logs.FindIndex(x => string.Equals(x, d.FileName, StringComparison.OrdinalIgnoreCase));
                if (at < 0) { logs.Insert(0, d.FileName); fillPick(); at = 0; }
                pick.SelectedIndex = at;
            }
        });
        bFolder.Click += (s, e) => Safe(() => { Directory.CreateDirectory(LogDir); System.Diagnostics.Process.Start("explorer.exe", "\"" + LogDir + "\""); });

        g.CurrentCellDirtyStateChanged += (s, e) => { if (g.IsCurrentCellDirty && g.CurrentCell is DataGridViewCheckBoxCell) g.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        g.CellValueChanged += (s, e) => { if (!fillingGrid) count(); };
        g.KeyDown += (s, e) => {   // 空白鍵：切換選取列的勾選
            if (e.KeyCode != Keys.Space || g.IsCurrentCellInEditMode) return;
            bool any = false, allOn = true;
            foreach (DataGridViewRow r in g.SelectedRows) { if (!((Core.RestoreItem)r.Tag).CanRestore) continue; any = true; if (!(r.Cells["Do"].Value is bool && (bool)r.Cells["Do"].Value)) allOn = false; }
            if (!any) return;
            foreach (DataGridViewRow r in g.SelectedRows) if (((Core.RestoreItem)r.Tag).CanRestore) r.Cells["Do"].Value = !allOn;
            e.Handled = true; count();
        };
        bAll.Click += (s, e) => { foreach (DataGridViewRow r in g.Rows) if (((Core.RestoreItem)r.Tag).CanRestore) r.Cells["Do"].Value = true; count(); };
        bNone.Click += (s, e) => { foreach (DataGridViewRow r in g.Rows) r.Cells["Do"].Value = false; count(); };
        bSel.Click += (s, e) => {
            var sel = new HashSet<DataGridViewRow>(); foreach (DataGridViewRow r in g.SelectedRows) sel.Add(r);
            foreach (DataGridViewRow r in g.Rows) r.Cells["Do"].Value = sel.Contains(r) && ((Core.RestoreItem)r.Tag).CanRestore;
            count();
        };
        bClose.Click += (s, e) => f.Close();
        bDo.Click += (s, e) => Safe(() => {
            g.EndEdit();
            var chosen = new List<Core.RestoreItem>();
            foreach (DataGridViewRow r in g.Rows) if (r.Cells["Do"].Value is bool && (bool)r.Cells["Do"].Value) chosen.Add((Core.RestoreItem)r.Tag);
            if (chosen.Count == 0) return;
            if (!UI.Confirm(f, "恢復", "要把勾選的 " + chosen.Count + " 個檔案改回原本的名稱嗎？", "改回去", "取消")) return;
            ReleasePreviews();   // 預覽中的檔案先放開，才改得了名
            f.Cursor = Cursors.WaitCursor;
            int[] res; try { res = Core.RestoreItems(chosen); } finally { f.Cursor = Cursors.Default; }
            foreach (var it in chosen) if (it.Done && !restored.Contains(it)) restored.Add(it);
            fill(true);
            string msg = "已改回 " + res[0] + " 個檔案。";
            if (res[1] > 0) msg += "\r\n有 " + res[1] + " 個沒辦法改回（狀態欄有寫原因）。";
            UI.Info(f, "恢復", msg);
        });

        UI.Apply(f); UI.StyleGrid(g); ApplyFonts(f);
        f.Shown += (s, e) => {
            if (logs.Count == 0) { info.Text = "還沒有任何恢復檔。每次執行改名都會自動在「" + LogDir + "」存一份恢復檔。"; count(); return; }
            int at = string.IsNullOrEmpty(startLog) ? 0 : Math.Max(0, logs.FindIndex(x => string.Equals(x, startLog, StringComparison.OrdinalIgnoreCase)));
            pick.SelectedIndex = at;
        };
        f.ShowDialog(this);
        f.Dispose();
        return restored;
    }

    // 某份恢復檔是否還有能改回去的檔案（決定「上一步」要不要保留它）
    static bool HasRestorable(string log)
    {
        try { return File.Exists(log) && Core.ReadRestore(log).Exists(x => x.CanRestore); } catch { return false; }
    }
}
