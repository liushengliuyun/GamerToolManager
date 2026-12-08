using System.Diagnostics;

namespace GamerToolManager;

public class MainForm : Form
{
    private readonly Store store = new();
    private List<GameEntry> entries = new();
    private HashSet<long> ownedApps;   // 已拥有 ∪ 家庭共享（已安装）：异步加载，完成前状态列维持原显示
    private HashSet<long> purchasedApps; // 其中真正属于本人账号的正版授权（不含家庭共享借入）
    private bool building;
    private bool fetchingNames;
    private bool busyPack; // 导入清单包进行中（防止重复触发）
    private int regSort; // 0=默认(已部署优先) 1=注册时间最新在上 2=最旧在上（启动时从设置恢复）
    private int pullSort; // 0=未按拉取时间排序 1=最新在上 2=最旧在上（与 regSort 互斥）
    private bool fOwned, fNotOwned, fDeployed, fNotDeployed; // 筛选状态：已拥有/未拥有、已注册/未注册
    private string stOutdated = "";   // SteamTools 版本过低的常驻状态栏提示（非空才显示）

    // 控件
    private DataGridView grid = new();
    private SplitContainer scTop = new();
    private SplitContainer scMain = new();
    private readonly TextBox txtPull = new();
    private Button btnPullGo;
    private int activePulls;
    private readonly HashSet<long> busyApps = new();
    private readonly TextBox txtSearch = new();
    private readonly RichTextBox rtbLog = new();
    private readonly ToolStripStatusLabel lblStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel pnlDetails = new();
    private readonly Label lblBig = new();
    private readonly Label lblInfo = new();
    private readonly Label lblHint = new();
    private Action repaintFilters = () => { }; // 筛选按钮重绘（BuildUi 里赋值；授权数据晚到时也要重绘）
    private Button btnOpenFolder, btnDeploy, btnRestore, btnLocate, btnDelLua, btnDelFolder, btnRename, btnFetch, btnRePull, btnUploadCollect, btnReExtract, btnExportPack;

    public MainForm()
    {
        store.Load(); // 必须在最前：窗口尺寸恢复依赖已加载的设置
        regSort = Math.Clamp(store.S.RegSort, 0, 2);
        Text = "GamerTool 管理器 v" + typeof(MainForm).Assembly.GetName().Version.ToString(3);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1140, 720);
        Font = new Font("Microsoft YaHei UI", 10f);
        // 恢复记忆的窗口大小（没有记忆或小于最小值时用默认）
        if (store.S.WinW >= MinimumSize.Width && store.S.WinH >= MinimumSize.Height)
            Size = new Size(store.S.WinW, store.S.WinH);
        else
            Size = new Size(1320, 810);
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        DoubleBuffered = true;

        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        BuildUi();
        RefreshAll();

        // 异步加载「已拥有/家庭共享」集合：有本机凭据才静默续登，不主动打扰登录；完成后状态列刷新
        _ = LoadOwnedAsync();

        // 代理探活/漂移自愈通知写进运行日志
        Store.ProxyNotice += msg => Log(msg,
            msg.StartsWith("⚠") ? LogKind.Warn : msg.StartsWith("✓") ? LogKind.Ok : LogKind.Info);

        Load += (_, _) =>
        {
            // 控件有实际尺寸后再设分割位置：先恢复最大化，再按当前宽度收敛记忆值
            try
            {
                if (store.S.WinMax)
                    WindowState = FormWindowState.Maximized;

                int defTop = Math.Max(scTop.Panel1MinSize, scTop.Width - (int)(400 * DeviceDpi / 96f));
                if (store.S.SplitTop > 0)
                    scTop.SplitterDistance = Math.Clamp(store.S.SplitTop, 150, Math.Max(300, scTop.Width - 150));
                else
                    scTop.SplitterDistance = defTop;

                int defMain = Math.Max(scMain.Panel1MinSize, scMain.Height - 175);
                if (store.S.SplitMain > 0)
                    scMain.SplitterDistance = Math.Clamp(store.S.SplitMain, 80, Math.Max(120, scMain.Height - 80));
                else
                    scMain.SplitterDistance = defMain;
            }
            catch { }

            if (store.S.AutoFetchNames)
                _ = FetchMissingNamesAsync(silent: true);

            // 启动静默检查更新(设置可关);发现新版才打扰,失败不提示
            if (store.S.AutoCheckUpdate)
                _ = CheckUpdateAsync(silent: true);
            // 首次运行引导：未装 SteamTools 且自带了安装包 → 主动提示
            if (!Store.SteamToolsInstalled && Store.BundledSteamToolsSetup() != null)
            {
                if (MessageBox.Show(this,
                        "未检测到 SteamTools（解锁依赖它保持运行）。\n\n是否现在运行程序自带的 SteamTools 安装包？",
                        "安装 SteamTools", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    RunSteamToolsInstaller();
                }
            }
            // 已装但版本低于 1.9 → 启动时提示升级（不阻塞使用，只在日志和状态栏提示）
            else if (Store.SteamToolsInstalled)
            {
                var stv = Store.SteamToolsVersion();
                if (stv == null || stv < Store.SteamToolsMinVersion)
                {
                    WarnSteamToolsOutdated(stv, interactive: false);
                    stOutdated = "      ⚠ SteamTools " + (stv == null ? "版本未知" : stv.ToString(3)) +
                                 " 偏低，建议升级到 " + Store.SteamToolsMinVersion.ToString(3) + "+（点【SteamTools】）";
                    UpdateStatus();
                }
            }
        };

        // 关闭时记忆布局：窗口宽高、最大化的判定、两个分割位置
        FormClosing += (_, e) =>
        {
            SteamExtractor.Default.Disconnect();
            try
            {
                if (WindowState == FormWindowState.Normal)
                {
                    store.S.WinW = Width;
                    store.S.WinH = Height;
                }
                store.S.WinMax = WindowState == FormWindowState.Maximized;
                store.S.SplitTop = scTop.SplitterDistance;
                store.S.SplitMain = scMain.SplitterDistance;
                store.SaveSettings();
            }
            catch { }
        };
    }

    // ================= 界面搭建 =================
    private void BuildUi()
    {
        // ---------- 顶部工具栏（流式布局，自动排布不重叠） ----------
        var top = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Theme.Panel };

        var title = new Label
        {
            Text = " GamerTool 管理器",
            Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
            ForeColor = Theme.Text,
            AutoSize = true,
            Dock = DockStyle.Left,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 16, 0),
        };

        var leftFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Panel,
            Padding = new Padding(0, 16, 0, 0),
        };
        var rightFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Panel,
            Padding = new Padding(0, 16, 12, 0),
        };

        Button ToolBtn(string text, EventHandler onClick)
        {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 34), Padding = new Padding(10, 0, 10, 0), Margin = new Padding(0, 0, 8, 0) };
            UiHelper.Style(b, false);
            b.Click += onClick;
            leftFlow.Controls.Add(b);
            return b;
        }

        ToolBtn("重启 Steam", async (_, _) => await PromptSteamRestartAsync("手动重启 Steam。"));
        ToolBtn("刷新", (_, _) => RefreshAll());
        ToolBtn("SteamTools", (_, _) => SteamToolsButton());
                ToolBtn("使用教程", (_, _) => ShowTutorial());
        ToolBtn("清单收集", (_, _) => ShowCollector());
        ToolBtn("设置", (_, _) => ShowSettings());

        var moreBtn = new Button
        {
            Text = "更多 ▾",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 34),
            Padding = new Padding(10, 0, 10, 0),
            Margin = new Padding(0, 0, 14, 0),
        };
        UiHelper.Style(moreBtn, false);
        moreBtn.Click += (s, _) =>
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false, BackColor = Theme.Panel, ForeColor = Theme.Text };
            var i0 = new ToolStripMenuItem("还原全部 —— 把所有已部署游戏一键还原成未破解") { ForeColor = Theme.Yellow, BackColor = Theme.Panel };
            i0.Click += async (s3, e3) => await RestoreAllAsync();
            var i1 = new ToolStripMenuItem("抓取全部名字 —— 给没名字的游戏联网补中文名") { ForeColor = Theme.Text, BackColor = Theme.Panel };
            i1.Click += async (s2, e2) => await FetchMissingNamesAsync(silent: false);
            var i2 = new ToolStripMenuItem("孤儿登记 —— 清理 appids.db 中的残留登记") { ForeColor = Theme.Text, BackColor = Theme.Panel };
            i2.Click += (_, _) => ShowOrphans();
            menu.Items.Add(i0);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(i1);
            menu.Items.Add(i2);
            menu.Items.Add(new ToolStripSeparator());
            var i4 = new ToolStripMenuItem("检查更新 —— 检查 GitHub 最新版本,新版本一键下载安装(镜像接力,免 VPN)")
            { ForeColor = Theme.Text, BackColor = Theme.Panel };
            i4.Click += async (s3, e3) => await CheckUpdateAsync(silent: false);
            menu.Items.Add(i4);
            menu.Items.Add(new ToolStripSeparator());
            var i3 = new ToolStripMenuItem("导入清单文件… —— 把别人分享的 .gtm 清单包导入（也可直接拖进主窗口）")
            { ForeColor = Theme.Text, BackColor = Theme.Panel };
            i3.Click += async (s3, e3) =>
            {
                using var ofd = new OpenFileDialog
                {
                    Title = "选择清单包文件",
                    Filter = "GamerTool 清单包 (*.gtm)|*.gtm|所有文件 (*.*)|*.*",
                };
                if (ofd.ShowDialog(this) == DialogResult.OK)
                    await ImportPackAsync(ofd.FileName);
            };
            menu.Items.Add(i3);
            menu.Show((Control)s, new Point(0, ((Control)s).Height));
        };

        txtSearch.BackColor = Theme.Input; txtSearch.ForeColor = Theme.Text;
        txtSearch.BorderStyle = BorderStyle.FixedSingle;
        rightFlow.Controls.Add(moreBtn);

        top.Controls.Add(rightFlow);
        top.Controls.Add(leftFlow);
        top.Controls.Add(title);

        // ---------- 拉取栏 / 搜索行 / 筛选行 ----------
        // 三行统一列线：标签列固定宽度（按最长的「拉取新游戏:」测算），
        // 于是每行的输入框左边缘对齐、按钮左边缘对齐（搜索框与拉取框同宽）。
        const int rowH = 44;
        var lblPull = new Label { Text = "拉取新游戏:", ForeColor = Theme.Sub };
        var lblSearch = new Label { Text = "搜索:", ForeColor = Theme.Sub };
        var lblFilter = new Label { Text = "筛选:", ForeColor = Theme.Sub };
        int lblW = new[] { lblPull.Text, lblSearch.Text, lblFilter.Text }
            .Max(t => TextRenderer.MeasureText(t, Font).Width) + Padding.Horizontal + 6;
        foreach (var l in new[] { lblPull, lblSearch, lblFilter })
        {
            l.AutoSize = false;
            l.Width = lblW;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.Margin = new Padding(0, 6, 10, 0);
        }

        var pullBar = new Panel { Dock = DockStyle.Top, Height = rowH, BackColor = Theme.Panel };
        var pullFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(14, 6, 0, 0),
        };
        txtPull.Font = new Font("Microsoft YaHei UI", 10.5f);
        txtPull.BackColor = Theme.Input; txtPull.ForeColor = Theme.Text; txtPull.BorderStyle = BorderStyle.FixedSingle;
        txtPull.Width = 480;
        txtPull.Margin = new Padding(0, 0, 10, 0);
        txtPull.PlaceholderText = "AppID / 游戏名 / 粘贴或拖入 Steam 链接";
        btnPullGo = new Button { Text = "开始拉取", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 32), Padding = new Padding(10, 0, 10, 0), Margin = new Padding(0, 0, 10, 0) };
        UiHelper.Style(btnPullGo, true);
        btnPullGo.Click += async (_, _) => await PullFromMainAsync();
        txtPull.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await PullFromMainAsync(); }
        };
        // 导入清单包：主界面一级入口（拉取 | 导入清单）
        var btnImportGo = new Button { Text = "导入清单", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 32), Padding = new Padding(10, 0, 10, 0), Margin = new Padding(0, 0, 10, 0) };
        UiHelper.Style(btnImportGo);
        btnImportGo.Click += async (_, _) =>
        {
            using var ofd = new OpenFileDialog
            {
                Title = "选择清单包文件",
                Filter = "GamerTool 清单包 (*.gtm)|*.gtm|所有文件 (*.*)|*.*",
            };
            if (ofd.ShowDialog(this) == DialogResult.OK)
                await ImportPackAsync(ofd.FileName);
        };
        pullFlow.Controls.Add(lblPull);
        pullFlow.Controls.Add(txtPull);
        pullFlow.Controls.Add(btnPullGo);
        pullFlow.Controls.Add(btnImportGo);
        pullBar.Controls.Add(pullFlow);

        // ---------- 搜索行（与拉取行同一列线：输入框同宽 → 按钮左右对齐） ----------
        var searchBar = new Panel { Dock = DockStyle.Top, Height = rowH, BackColor = Theme.Panel };
        var searchFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(14, 6, 0, 0),
        };
        txtSearch.Font = txtPull.Font; // 与拉取框同字号，高度与基线一致
        txtSearch.BackColor = Theme.Input; txtSearch.ForeColor = Theme.Text;
        txtSearch.BorderStyle = BorderStyle.FixedSingle;
        txtSearch.Width = txtPull.Width;
        txtSearch.Margin = new Padding(0, 0, 10, 0);
        txtSearch.PlaceholderText = "游戏名 / AppID";
        var btnSearchGo = new Button { Text = "搜索", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 32), Padding = new Padding(14, 0, 14, 0), Margin = new Padding(0, 0, 0, 0) };
        UiHelper.Style(btnSearchGo, true);
        // 显式触发：点【搜索】或回车才过滤（避免边打字边整表重建）
        void ApplySearch() => RebuildGrid();
        btnSearchGo.Click += (_, _) => ApplySearch();
        txtSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ApplySearch(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; txtSearch.Text = ""; ApplySearch(); }
        };
        searchFlow.Controls.Add(lblSearch);
        searchFlow.Controls.Add(txtSearch);
        searchFlow.Controls.Add(btnSearchGo);
        searchBar.Controls.Add(searchFlow);

        // ---------- 筛选行（单独一行，按钮与上面两行的输入框左边缘对齐） ----------
        var filterBar = new Panel { Dock = DockStyle.Top, Height = rowH, BackColor = Theme.Panel };
        var filterFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(14, 6, 0, 0),
        };
        filterFlow.Controls.Add(lblFilter);

        // 两颗状态灯按钮：按「当前是否命中」重绘（未选=暗色，选中=对应主题色）
        var toggles = new List<(Button btn, Func<bool> get, Color on)>();
        void RepaintFilters()
        {
            foreach (var (b, get, on) in toggles)
            {
                bool live = get();
                b.BackColor = live ? on : Theme.Input;
                b.ForeColor = live ? Color.White : Theme.Sub;
                b.FlatAppearance.BorderColor = live ? on : Theme.Border;
            }
        }
        Button FilterToggle(string text, Func<bool> get, Action<bool> set, Color onColor)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(0, 30),
                Padding = new Padding(10, 0, 10, 0),
                Margin = new Padding(0, 0, 8, 0),
                FlatStyle = FlatStyle.Flat,
            };
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.MouseOverBackColor = Theme.Hover;
            b.FlatAppearance.MouseDownBackColor = Theme.Active;
            b.Cursor = Cursors.Hand;
            b.Click += (_, _) => { set(!get()); RepaintFilters(); RebuildGrid(); };
            toggles.Add((b, get, onColor));
            filterFlow.Controls.Add(b);
            return b;
        }
        // 每对互斥（都未选 = 不按这一维筛选）
        FilterToggle("已拥有", () => fOwned, v => { fOwned = v; if (v) fNotOwned = false; }, Theme.Accent);
        FilterToggle("未拥有", () => fNotOwned, v => { fNotOwned = v; if (v) fOwned = false; }, Theme.Yellow);
        filterFlow.Controls.Add(new Panel { Width = 1, Height = 22, BackColor = Theme.Border, Margin = new Padding(6, 5, 14, 0) });
        FilterToggle("已注册", () => fDeployed, v => { fDeployed = v; if (v) fNotDeployed = false; }, Theme.Green);
        FilterToggle("未注册", () => fNotDeployed, v => { fNotDeployed = v; if (v) fDeployed = false; }, Theme.Red);
        var btnFilterReset = new Button { Text = "清除筛选", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 30), Padding = new Padding(10, 0, 10, 0), Margin = new Padding(21, 0, 0, 0) };
        UiHelper.Style(btnFilterReset);
        btnFilterReset.Click += (_, _) =>
        {
            fOwned = fNotOwned = fDeployed = fNotDeployed = false;
            RepaintFilters();
            txtSearch.Text = "";
            RebuildGrid();
        };
        filterFlow.Controls.Add(btnFilterReset);
        repaintFilters = RepaintFilters;
        RepaintFilters();
        filterBar.Controls.Add(filterFlow);

        // ---------- 主区 ----------
        scTop = new SplitContainer
        {
            Dock = DockStyle.Fill,
            FixedPanel = FixedPanel.Panel2,
            BackColor = Theme.Back,
        };
        grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = Theme.Back,
            BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            MultiSelect = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            RowHeadersVisible = false,
            EnableHeadersVisualStyles = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            GridColor = Theme.Border,
        };
        grid.RowTemplate.Height = 32;
        grid.ColumnHeadersHeight = 36;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Panel,
            ForeColor = Theme.Sub,
            SelectionBackColor = Theme.Panel,
            SelectionForeColor = Theme.Sub,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            Padding = new Padding(4, 0, 0, 0),
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Back,
            ForeColor = Theme.Text,
            SelectionBackColor = Color.FromArgb(43, 58, 90),
            SelectionForeColor = Theme.Text,
            Padding = new Padding(4, 0, 0, 0),
        };
        grid.Columns.Add("cName", "游戏名");
        grid.Columns.Add("cId", "AppID");
        grid.Columns.Add("cState", "Steam 注册");
        grid.Columns.Add("cReg", "注册时间");
        grid.Columns.Add("cPull", "拉取时间");
        grid.Columns.Add("cFolder", "本地文件夹");
        grid.Columns.Add("cMani", "清单");
        grid.Columns[0].FillWeight = 190;
        grid.Columns[1].FillWeight = 70;
        grid.Columns[2].FillWeight = 82;
        grid.Columns[3].FillWeight = 95;
        grid.Columns[4].FillWeight = 95;
        grid.Columns[5].FillWeight = 72;
        grid.Columns[6].FillWeight = 45;
        grid.ColumnHeaderMouseClick += (_, e) => CycleSort(grid.Columns[e.ColumnIndex].Name);
        grid.SelectionChanged += (_, _) => { if (!building) UpdateDetails(); };

        // 「已拥有+已部署」并存时同格双色自绘（单格原生只支持一色）
        grid.CellPainting += (_, e) =>
        {
            if (e.ColumnIndex != grid.Columns["cState"].Index || e.RowIndex < 0) return;
            if (grid.Rows[e.RowIndex].Tag is not GameEntry en || !(en.Owned && en.Deployed)) return;
            e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.Border
                                  | DataGridViewPaintParts.Focus | DataGridViewPaintParts.ContentBackground);
            int x = e.CellBounds.Left + 4;
            int y = e.CellBounds.Top + (e.CellBounds.Height - Font.Height) / 2;
            foreach (var (s, c) in new[] { ("✓ 已拥有 ", Theme.Accent), ("● 已部署", Theme.Green) })
            {
                TextRenderer.DrawText(e.Graphics, s, Font, new Point(x, y), c);
                x += TextRenderer.MeasureText(e.Graphics, s, Font).Width;
            }
            e.Handled = true;
        };
        grid.CellMouseDoubleClick += (s, e) =>
        {
            if (e.RowIndex < 0) return;
            if (grid.Rows[e.RowIndex].Tag is not GameEntry g) return;
            try
            {
                if (grid.Columns[e.ColumnIndex].Name == "cId") // AppID 列 → 复制 AppID
                {
                    Clipboard.SetText(g.AppId.ToString());
                    Log("✓ 已复制 AppID: " + g.AppId, LogKind.Ok);
                }
                else // 其他列 → 复制游戏名
                {
                    Clipboard.SetText(g.DisplayName);
                    Log("✓ 已复制游戏名: " + g.DisplayName, LogKind.Ok);
                }
            }
            catch (Exception ex)
            {
                Log("✕ 复制失败: " + ex.Message, LogKind.Err);
            }
        };
        scTop.Panel1.Controls.Add(grid);

        // ---------- 右侧详情 ----------
        pnlDetails.Dock = DockStyle.Fill;
        pnlDetails.BackColor = Theme.Panel;
        pnlDetails.Padding = new Padding(14);

        lblBig.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
        lblBig.ForeColor = Theme.Text;
        lblBig.Dock = DockStyle.Top;
        lblBig.AutoSize = true;

        lblInfo.Dock = DockStyle.Top;
        lblInfo.AutoSize = true;
        lblInfo.ForeColor = Theme.Sub;
        lblInfo.Font = new Font("Microsoft YaHei UI", 9.25f);
        lblInfo.Text = "在左侧选择一个游戏";

        lblHint.Dock = DockStyle.Top;
        lblHint.AutoSize = true;
        lblHint.ForeColor = Theme.Yellow;
        lblHint.Font = new Font("Microsoft YaHei UI", 8.75f);
        lblHint.Text = "";

        // 双列流式按钮：AutoSize 随文字/字体缩放自适应，放不下自动换行，任何 DPI 都不会挤在一起
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoScroll = true, // 极端缩放下的最后防线（可滚动总比被裁好）
            BackColor = Theme.Panel,
            Padding = new Padding(0, 2, 0, 0),
        };
        Button ActBtn(string t, ref Button field, EventHandler onClick, bool danger = false)
        {
            var b = new Button
            {
                Text = t,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(150, 34), // 宽随文字增长，高随字体增长
                Margin = new Padding(2, 2, 2, 2),
            };
            UiHelper.Style(b, false);
            b.Font = new Font("Microsoft YaHei UI", 9f);
            if (danger)
            {
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(84, 42, 40);
                b.FlatAppearance.MouseDownBackColor = Color.FromArgb(104, 48, 44);
            }
            b.Click += onClick;
            stack.Controls.Add(b);
            field = b;
            return b;
        }
        ActBtn("打开清单文件夹", ref btnOpenFolder, (_, _) => OpenExplorer(Selected()?.Folder));
        ActBtn("部署到 Steam 解锁", ref btnDeploy, async (_, _) => await DeploySelectedAsync());
        ActBtn("重新拉取清单", ref btnRePull, async (_, _) => await RePullSelectedAsync());
        ActBtn("重新从 Steam 提取", ref btnReExtract, async (_, _) => await ReExtractSelectedAsync());
        ActBtn("上传到收集库", ref btnUploadCollect, async (_, _) => await UploadSelectedToCollectAsync());
        ActBtn("导出清单文件", ref btnExportPack, async (_, _) => await ExportPackAsync());
        ActBtn("还原未破解", ref btnRestore, async (_, _) => await RestoreSelectedAsync(), danger: true);
        ActBtn("定位已部署 Lua", ref btnLocate, (_, _) => LocateDeployed());
        ActBtn("删除 Lua 文件", ref btnDelLua, (_, _) => DeleteSourceLua(), danger: true);
        ActBtn("删除清单文件夹", ref btnDelFolder, (_, _) => DeleteGameFolder(), danger: true);
        ActBtn("重命名", ref btnRename, (_, _) => RenameSelected());
        ActBtn("抓取游戏名", ref btnFetch, async (_, _) => await FetchSelectedNameAsync());

        pnlDetails.Controls.Add(stack);
        pnlDetails.Controls.Add(lblHint);
        pnlDetails.Controls.Add(lblInfo);
        pnlDetails.Controls.Add(lblBig);
        pnlDetails.Controls.SetChildIndex(stack, 0);
        pnlDetails.Controls.SetChildIndex(lblHint, 1);
        pnlDetails.Controls.SetChildIndex(lblInfo, 2);
        pnlDetails.Controls.SetChildIndex(lblBig, 3);
        scTop.Panel2.Controls.Add(pnlDetails);

        // ---------- 底部日志 ----------
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 168, BackColor = Color.FromArgb(18, 20, 26), Padding = new Padding(0, 6, 0, 0) };
        var logHead = new Label { Text = " 运行日志", Dock = DockStyle.Top, AutoSize = true, ForeColor = Theme.Sub, BackColor = Theme.Panel };
        rtbLog.Dock = DockStyle.Fill;
        rtbLog.BackColor = Color.FromArgb(18, 20, 26);
        rtbLog.ForeColor = Theme.Text;
        rtbLog.Font = new Font("Microsoft YaHei UI", 9f);
        rtbLog.ReadOnly = true;
        rtbLog.BorderStyle = BorderStyle.None;
        rtbLog.DetectUrls = false;
        bottom.Controls.Add(rtbLog);
        bottom.Controls.Add(logHead);

        scMain = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            FixedPanel = FixedPanel.Panel2,
            BackColor = Theme.Border,
        };
        scMain.Panel1.Controls.Add(scTop);
        scMain.Panel2.Controls.Add(bottom);

        var status = new StatusStrip { BackColor = Theme.Panel, SizingGrip = true };
        status.Items.Add(lblStatus);
        lblStatus.ForeColor = Theme.Sub;

        Controls.Add(scMain);
        Controls.Add(status);
        Controls.Add(filterBar);
        Controls.Add(searchBar);
        Controls.Add(pullBar);
        Controls.Add(top);

        // ---------- 拖拽 Steam 链接 / [appid] 文件夹 → 识别后自动拉取 ----------
        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.Text) || e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            // .gtm 清单包优先识别：拖入即导入（在 AppID 解析之前）
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files is { Length: > 0 } && files[0].EndsWith(ManifestPack.Ext, StringComparison.OrdinalIgnoreCase))
                {
                    Log("拖入清单包: " + files[0], LogKind.Info);
                    _ = ImportPackAsync(files[0]);
                    return;
                }
            }
            long? id = null;
            try
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    if (files is { Length: > 0 }) id = Store.ExtractAppIdFromPath(files[0]);
                }
                if (id == null)
                {
                    string t = e.Data.GetData(DataFormats.Text) as string
                                ?? e.Data.GetData(DataFormats.StringFormat) as string;
                    id = Store.ExtractAppId(t);
                }
            }
            catch { }
            if (id != null)
            {
                Log("拖入内容识别 AppID " + id + "，开始拉取…", LogKind.Info);
                txtPull.Text = id.ToString();
                _ = PullFromMainAsync();
            }
            else
            {
                MessageBox.Show(this,
                    "无法从拖入的内容识别 AppID。\n支持: Steam 商店链接 / steam:// 链接 / 纯 AppID 数字 / [AppID] 文件夹",
                    "拖拽拉取", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };

        Log("就绪。GamerTool: " + store.S.GamerToolDir + " | Steam: " + (store.SteamDirEff == "" ? "未检测到" : store.SteamDirEff), LogKind.Info);
        Log("提示: 把 Steam 商店链接拖进窗口（或复制粘贴到上方输入框）即可直接搜索拉取。", LogKind.Warn);
        if (store.SteamDirEff == "")
            Log("⚠ 未检测到 Steam 目录，部署/还原不可用 —— 请到【设置】手动指定。", LogKind.Warn);
    }

    // ================= 数据与刷新 =================
    private GameEntry Selected()
    {
        if (grid.CurrentRow?.Tag is GameEntry e) return e;
        int i = grid.CurrentRow?.Index ?? -1;
        if (i >= 0 && i < grid.Rows.Count && grid.Rows[i].Tag is GameEntry e2) return e2;
        return null;
    }

    /// <summary>当前多选的全部游戏（Ctrl/Shift 点选；单选时即一个）。</summary>
    private List<GameEntry> SelectedMany() =>
        grid.SelectedRows.Cast<DataGridViewRow>()
            .Where(r => r.Tag is GameEntry)
            .Select(r => (GameEntry)r.Tag)
            .ToList();

    private void RefreshAll(bool keepSelection = true)
    {
        long sel = Selected()?.AppId ?? -1;
        entries = store.Scan();
        foreach (var e in entries)
        {
            e.Owned = ownedApps != null && ownedApps.Contains(e.AppId);
            e.Purchased = ownedApps == null ? null : purchasedApps != null && purchasedApps.Contains(e.AppId);
        }
        RebuildGrid();
        if (keepSelection && sel >= 0)
        {
            foreach (DataGridViewRow r in grid.Rows)
                if (r.Tag is GameEntry e && e.AppId == sel) { r.Selected = true; break; }
        }
        UpdateStatus();
        UpdateDetails();
    }

    /// <summary>表头点击 → 该列排序循环切换（注册/拉取时间互斥，避免双箭头误导）。</summary>
    internal void CycleSort(string columnName)
    {
        if (columnName == "cReg")
        {
            regSort = (regSort + 1) % 3; // 默认 → 最新在上 → 最旧在上
            pullSort = 0;
        }
        else if (columnName == "cPull")
        {
            pullSort = (pullSort + 1) % 3;
            regSort = 0;
        }
        else return;
        store.S.RegSort = regSort;
        store.SaveSettings();
        RefreshAll();
    }

    /// <summary>测试/自检用：当前表格行（按显示顺序）的 AppID 列表。</summary>
    internal List<long> RowAppIds() =>
        grid.Rows.Cast<DataGridViewRow>().Select(r => ((GameEntry)r.Tag).AppId).ToList();

    internal int RowCount => grid.Rows.Count;
    internal string FirstRowText => grid.Rows.Count == 0 ? "(空)" :
        string.Join(" | ", grid.Rows[0].Cells.Cast<DataGridViewCell>().Select(c => c.Value?.ToString()));
    internal List<string> GridPreview(int n) =>
        grid.Rows.Cast<DataGridViewRow>().Take(n)
            .Select(r => r.Cells[1].Value + " " + r.Cells[4].Value)
            .ToList();

    /// <summary>测试/自检用：设置筛选与搜索并重建表格（不依赖鼠标）。</summary>
    internal void SetFilterForTest(string search, bool owned, bool notOwned, bool deployed, bool notDeployed)
    {
        txtSearch.Text = search ?? "";
        fOwned = owned; fNotOwned = notOwned; fDeployed = deployed; fNotDeployed = notDeployed;
        repaintFilters();
        RebuildGrid();
    }

    /// <summary>测试/自检用：注入「已拥有 / 本人购买」集合（真实数据要靠 Steam 登录）。</summary>
    internal void SetOwnedForTest(HashSet<long> owned, HashSet<long> purchased)
    {
        ownedApps = owned;
        purchasedApps = purchased;
        RefreshAll();
    }

    private void RebuildGrid()
    {
        building = true;
        string q = txtSearch.Text.Trim();
        var baseQ = entries.Where(e =>
        {
            if (q == "") return true;
            return e.AppId.ToString().Contains(q) ||
                   (e.CustomName ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                   (e.FetchedName ?? "").Contains(q, StringComparison.OrdinalIgnoreCase);
        });
        // 筛选：两维各自互斥（已拥有/未拥有、已注册/未注册），两维之间取交集
        // 「已拥有」按本人购买/入库的正版授权判定（家庭共享借入的不算），「未拥有」是所有非正版条目
        var filtered = baseQ.Where(e =>
            (!fOwned || e.Purchased == true) &&
            (!fNotOwned || e.Purchased != true) &&
            (!fDeployed || e.Deployed) &&
            (!fNotDeployed || !e.Deployed));
        var view = pullSort switch
        {
            1 => filtered.OrderByDescending(e => e.PullTime ?? DateTime.MinValue).ToList(),
            2 => filtered.OrderBy(e => e.PullTime ?? DateTime.MaxValue).ToList(),
            _ => regSort switch
            {
                1 => filtered.OrderByDescending(e => e.RegTime ?? DateTime.MinValue).ToList(),
                2 => filtered.OrderBy(e => e.RegTime ?? DateTime.MaxValue).ToList(),
                _ => filtered.OrderByDescending(e => e.Deployed).ThenBy(e => e.AppId).ToList(),
            },
        };

        grid.Columns["cReg"].HeaderText = "注册时间" + (regSort == 1 ? " ↓" : regSort == 2 ? " ↑" : "");
        grid.Columns["cPull"].HeaderText = "拉取时间" + (pullSort == 1 ? " ↓" : pullSort == 2 ? " ↑" : "");

        grid.Rows.Clear();
        foreach (var e in view)
        {
            int i = grid.Rows.Add(
                e.DisplayName,
                e.AppId.ToString(),
                e.Owned && e.Deployed ? "✓ 已拥有 ● 已部署" : e.Owned ? "✓ 已拥有" : e.Deployed ? "● 已部署" : "○ 未注册",
                e.RegTime.HasValue ? e.RegTime.Value.ToString("MM-dd HH:mm") : "—",
                e.PullTime.HasValue ? e.PullTime.Value.ToString("MM-dd HH:mm") : "—",
                e.FolderExists ? (e.Empty ? "空" : "✓") : "—",
                e.LocalManifests.Count.ToString());
            grid.Rows[i].Tag = e;
            grid.Rows[i].Cells[2].Style.ForeColor = e.Owned ? Theme.Accent : (e.Deployed ? Theme.Green : Theme.Sub);
            grid.Rows[i].Cells[3].Style.ForeColor = e.RegTime.HasValue ? Theme.Text : Theme.Sub;
            grid.Rows[i].Cells[4].Style.ForeColor = e.PullTime.HasValue ? Theme.Text : Theme.Sub;
            grid.Rows[i].Cells[5].Style.ForeColor = !e.FolderExists ? Theme.Sub : (e.Empty ? Theme.Red : Theme.Text);
            grid.Rows[i].Cells[5].Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.Rows[i].Cells[6].Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        }
        building = false;
        // 筛选后可能为空：不再强行选第一行，让详情区显示「未选择」
        if (grid.Rows.Count > 0) grid.Rows[0].Selected = true;
        UpdateStatus();
        UpdateDetails();
    }

    private void UpdateStatus()
    {
        int deployed = entries.Count(e => e.Deployed);
        string ownedTxt = ownedApps == null ? "已拥有 —（授权未加载）" : $"已拥有 {entries.Count(e => e.Owned)} 个";
        string shown = grid.Rows.Count == entries.Count ? "" : $"（显示 {grid.Rows.Count} 个）";
        string warn = (fOwned || fNotOwned) && ownedApps == null ? "      ⚠ 已拥有筛选需要 Steam 授权数据（登录过 Steam 才会加载）" : "";
        lblStatus.Text = $"  游戏 {entries.Count} 个{shown} · Steam 已部署 {deployed} 个 · {ownedTxt}{warn}{stOutdated}      " +
                          $"GamerTool: {store.S.GamerToolDir}      Steam: {(store.SteamDirEff == "" ? "未检测到" : store.SteamDirEff)}";
    }

    private void UpdateDetails()
    {
        var e = Selected();
        bool any = e != null;
        btnOpenFolder.Enabled = any && e.FolderExists;
        btnDeploy.Enabled = any && e.SourceLuaExists;
        btnRePull.Enabled = any && e.FolderExists && !AppBusy(e.AppId);
        btnReExtract.Enabled = any && e.FolderExists && !AppBusy(e.AppId);
        btnUploadCollect.Enabled = any && e.FolderExists && (e.SourceLuaExists || e.LocalManifests.Count > 0);
        btnExportPack.Enabled = SelectedMany().Any(s => s.FolderExists && (s.LocalManifests.Count > 0 || s.SourceLuaExists));
        btnRestore.Enabled = any && (e.Deployed || (store.SteamDirEff != "" && store.RegisteredDbIds(e).Count > 0));
        btnLocate.Enabled = any && e.Deployed;
        btnDelLua.Enabled = any && e.SourceLuaExists;
        btnDelFolder.Enabled = any && e.FolderExists;
        btnRename.Enabled = any;
        btnFetch.Enabled = any && !fetchingNames;

        if (!any)
        {
            lblBig.Text = "未选择游戏";
            lblInfo.Text = "";
            lblHint.Text = "";
            return;
        }

        lblBig.Text = e.DisplayName;
        int dcFiles = store.DepotCacheFiles(e).Count;
        var dbIds = store.RegisteredDbIds(e);
        string ownLine = e.Purchased == true ? "✓ 已拥有（本人购买/入库）"
            : e.Owned ? "✓ 已拥有（家庭共享借入）"
            : e.Purchased == null ? "… 授权数据未加载"
            : e.Deployed ? "● 已注册解锁" : "○ 未拥有 · 未注册";
        lblInfo.Text =
            "AppID:   " + e.AppId + "\n" +
            "本地:     " + (e.FolderExists ? e.Folder : "（清单文件夹不存在）") + "\n" +
            "Lua:      " + (e.SourceLuaExists ? "✓ 已生成" : "— 未生成") + "\n" +
            "Steam:  " + ownLine + "\n" +
            "清单:     本地 " + e.LocalManifests.Count + " 个 · depotcache 占用 " + dcFiles + " 个\n" +
            "拉取:     " + (e.PullTime.HasValue ? e.PullTime.Value.ToString("yyyy-MM-dd HH:mm") : "—") + "\n" +
            "登记库:  appids.db 命中 " + dbIds.Count + " 行";

        lblHint.Text = "";
        if (e.Empty)
            lblHint.Text = "⚠ 拉取文件夹存在但未生成解锁 Lua（拉取失败或该游戏不在清单仓库）—— 无法注册，可删除文件夹后重新拉取。";
        else if (e.Deployed && !e.FolderExists)
            lblHint.Text = "该游戏已在 Steam 注册，但本地清单文件夹已删除 —— 仍可直接【还原未破解】。";
        else if (!e.Deployed && e.FolderExists)
            lblHint.Text = "已拉取但未部署 —— 点击【部署到 Steam】注册解锁。";
    }

    // ================= SteamTools 检测 / 安装 =================
    private void SteamToolsButton()
    {
        if (Store.SteamToolsInstalled)
        {
            var v = Store.SteamToolsVersion();
            Log("✓ SteamTools 已安装: " + Store.SteamToolsExe + (v == null ? "" : "（版本 " + v.ToString(3) + "）"), LogKind.Ok);
            if (v == null || v < Store.SteamToolsMinVersion)
                WarnSteamToolsOutdated(v, interactive: true);
            else
                OpenExplorer(Path.GetDirectoryName(Store.SteamToolsExe));
            return;
        }
        TryInstallSteamTools();
    }

    /// <summary>SteamTools 版本过低提醒（启动时只写日志，用户点【SteamTools】时弹窗并可一键升级）。</summary>
    private void WarnSteamToolsOutdated(Version v, bool interactive)
    {
        string have = v == null ? "无法读取版本" : v.ToString(3);
        string msg = $"SteamTools 版本偏低（当前 {have}，推荐 {Store.SteamToolsMinVersion.ToString(3)} 及以上）。\n" +
                     "建议用内置安装包升级到最新版再部署，避免旧版兼容问题。";
        Log("⚠ " + msg.Replace("\n", " "), LogKind.Warn);
        if (!interactive) return;

        var setup = Store.BundledSteamToolsSetup();
        var r = MessageBox.Show(this,
            msg + (setup == null
                ? "\n\n程序目录下没有内置安装包，请到 SteamTools 官网下载安装。"
                : $"\n\n是否现在运行内置安装包升级？\n{setup}"),
            "SteamTools 需要升级",
            setup == null ? MessageBoxButtons.OK : MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (setup != null && r == DialogResult.Yes)
        {
            RunSteamToolsInstaller();
            Log("升级完成后点【刷新】重新检测版本。", LogKind.Info);
        }
    }

    private void TryInstallSteamTools()
    {
        var setup = Store.BundledSteamToolsSetup();
        if (setup == null)
        {
            MessageBox.Show(this,
                "未检测到 SteamTools，且程序目录下没有内置安装包（bundled\\st-setup-*.exe）。\n请从 SteamTools 官网下载安装后，点【刷新】。",
                "SteamTools", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (MessageBox.Show(this,
                "将运行内置的 SteamTools 安装向导：\n" + setup + "\n\n安装完成后点【刷新】。",
                "安装 SteamTools", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        RunSteamToolsInstaller();
    }

    private void RunSteamToolsInstaller()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Store.BundledSteamToolsSetup())
            {
                UseShellExecute = true,
                Verb = "runas", // 安装器需要管理员权限
            });
            Log("已启动 SteamTools 安装向导，请在向导中完成安装。", LogKind.Ok);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Log("已取消安装（UAC 被取消）。", LogKind.Warn);
        }
        catch (Exception ex)
        {
            Log("✕ 启动安装器失败: " + ex.Message, LogKind.Err);
        }
    }

    // ================= 教程 =================
    private void ShowTutorial()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "使用教程.txt");
        if (!File.Exists(path))
            path = Path.Combine(store.S.GamerToolDir, "使用教程.txt");
        using var d = new TutorialDialog(store, path);
        d.ShowDialog(this);
    }

    // ================= 操作 =================
    private void Log(string msg, LogKind kind = LogKind.Info)
    {
        if (rtbLog.IsDisposed) return;
        void Do()
        {
            rtbLog.SelectionStart = rtbLog.TextLength;
            rtbLog.SelectionLength = 0;
            rtbLog.SelectionColor = kind switch
            {
                LogKind.Ok => Theme.Green,
                LogKind.Warn => Theme.Yellow,
                LogKind.Err => Theme.Red,
                LogKind.Tool => Theme.ToolC,
                _ => Theme.Text,
            };
            rtbLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + "\n");
            rtbLog.SelectionStart = rtbLog.TextLength;
            rtbLog.ScrollToCaret();
        }
        if (rtbLog.InvokeRequired) rtbLog.BeginInvoke(Do);
        else Do();
    }

    private void OpenExplorer(string path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            MessageBox.Show(this, "目录不存在:\n" + path, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
    }

    private void LocateDeployed()
    {
        var e = Selected();
        if (e == null || !e.Deployed) return;
        Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + e.DeployedLuaPath + "\"") { UseShellExecute = true });
    }

    // ---- 并发拉取任务管理（UI 线程访问）----
    private bool AppBusy(long id) => busyApps.Contains(id);

    private void PullBegin(long? id)
    {
        if (id.HasValue) busyApps.Add(id.Value);
        activePulls++;
        UpdatePullUi();
        UpdateDetails();
    }

    private void PullEnd(long? id)
    {
        if (id.HasValue) busyApps.Remove(id.Value);
        activePulls = Math.Max(0, activePulls - 1);
        UpdatePullUi();
        UpdateDetails();
    }

    private void UpdatePullUi()
    {
        btnPullGo.Text = activePulls > 0 ? $"拉取中({activePulls})…" : "开始拉取";
    }

    private async Task PullFromMainAsync()
    {
        string input = txtPull.Text.Trim();
        if (input.Length == 0)
        {
            MessageBox.Show(this, "请输入 AppID 或游戏名（也可以把商店链接直接拖进窗口）。", "拉取", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        await PullNativeAsync(input);
    }

    private async Task PullNativeAsync(string input)
    {
        long appid;
        string name = null;

        // 拖拽/粘贴的链接先尝试直接解析 AppID
        var linkId = Store.ExtractAppId(input);
        if (linkId != null)
        {
            appid = linkId.Value;
            Log("链接解析 AppID: " + appid, LogKind.Info);
            try { name = await Store.FetchGameNameAsync(appid, store.ProxyEff); } catch { }
        }
        else if (long.TryParse(input, out appid) && input.Length >= 4)
        {
            Log("输入 AppID: " + appid, LogKind.Info);
            try { name = await Store.FetchGameNameAsync(appid, store.ProxyEff); } catch { }
        }
        else
        {
            Log("搜索 Steam 商店: " + input, LogKind.Info);
            List<(long id, string name)> matches;
            try { matches = await Store.NativePuller.SearchGamesAsync(input, store.ProxyEff); }
            catch (Exception ex) { Log("✕ 搜索失败: " + ex.Message, LogKind.Err); return; }
            if (matches.Count == 0)
            {
                Log("✕ 未搜索到匹配的游戏（可尝试英文名或直接输 AppID）。", LogKind.Warn);
                return;
            }
            if (matches.Count == 1)
            {
                appid = matches[0].id;
                name = matches[0].name;
            }
            else
            {
                using var chooser = new GameChooser(matches.Take(15).ToList());
                if (chooser.ShowDialog(this) != DialogResult.OK)
                {
                    Log("已取消选择。", LogKind.Warn);
                    return;
                }
                appid = chooser.PickId;
                name = chooser.PickName;
            }
            Log("选中: " + name + "  (" + appid + ")", LogKind.Ok);
        }

        if (name != null)
        {
            if (!store.Records.TryGetValue(appid, out var rec))
            {
                rec = new GameRecord { AppId = appid };
                store.Records[appid] = rec;
            }
            rec.FetchedName = name;
            store.SaveRecords();
        }

        if (AppBusy(appid))
        {
            Log(appid + " 已在拉取中，不重复发起。", LogKind.Warn);
            return;
        }

        PullBegin(appid);
        try
        {
            Store.NativePuller.Result res;
            try
            {
                res = await Store.NativePuller.PullAsync(appid, name, store.S.GamerToolDir, store.ProxyEff,
                    (t, k) => Log(t, k), CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log("✕ 原生拉取异常: " + ex.Message, LogKind.Err);
                return;
            }
            if (res == null)
            {
                Log("✕ 所有清单仓库都没有该游戏的分支（可能尚未收录）。", LogKind.Err);
                return;
            }
            Log("✓ 原生拉取完成: " + res.Dir + "（" + res.Files + " 个文件 ← " + res.Repo + "）" +
                (res.FailedFiles > 0 ? "，⚠ " + res.FailedFiles + " 个文件下载失败" : "") +
                " —— 点【部署 / 加入 SteamTools 管理】解锁", LogKind.Ok);
            txtPull.Text = appid.ToString();
        }
        finally
        {
            PullEnd(appid);
            RefreshAll();
        }
    }

    private async Task RePullSelectedAsync()
    {
        var e = Selected();
        if (e == null || !e.FolderExists) return;
        if (AppBusy(e.AppId))
        {
            Log(e.AppId + " 已在拉取中，不重复发起。", LogKind.Warn);
            return;
        }
        PullBegin(e.AppId);
        try
        {
            Log($"重新拉取 {e.DisplayName}（{e.AppId}）的最新清单，覆盖旧文件…", LogKind.Info);
            var res = await Store.NativePuller.PullAsync(e.AppId, null, store.S.GamerToolDir, store.ProxyEff,
                (t, k) => Log(t, k), CancellationToken.None, existingDir: e.Folder, force: true);
            if (res == null)
                Log("✕ 所有仓库都没有该游戏的分支。", LogKind.Err);
            else
                Log($"✓ 重新拉取完成（{res.Files} 个文件 ← {res.Repo}）" +
                    (res.FailedFiles > 0 ? "，⚠ " + res.FailedFiles + " 个文件失败" : "") +
                    "，重新【部署】一次即可更新 Steam 侧内容。", LogKind.Ok);
        }
        catch (Exception ex)
        {
            Log("✕ 重新拉取失败: " + ex.Message, LogKind.Err);
        }
        finally
        {
            PullEnd(e.AppId);
            RefreshAll();
        }
    }

    private async Task DeploySelectedAsync()
    {
        var targets = SelectedMany().Where(e => e.SourceLuaExists).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show(this, "选中的游戏没有可部署的解锁 Lua（先拉取或提取）。", "部署", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // 单选：保持原有体验（部署 + 提示重启）
        if (targets.Count == 1)
        {
            var e = targets[0];
            try
            {
                var r = store.Deploy(e);
                Log($"✓ 已部署 {e.DisplayName}（{e.AppId}）：Lua→stplug-in、{e.LocalManifests.Count} 个清单→depotcache（共 {r.Files} 个文件）" +
                    (r.DbRows > 0 ? $"，新增 SteamTools 登记 {r.DbRows} 行" : "") +
                    (r.DbErrors > 0 ? "（⚠ appids.db 写入失败）" : ""), LogKind.Ok);
                RefreshAll();
                await PromptSteamRestartAsync("部署完成。Steam 需要重启后才会看到新的解锁内容。");
            }
            catch (Exception ex)
            {
                Log("✕ 部署失败: " + ex.Message, LogKind.Err);
                MessageBox.Show(this, "部署失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }

        // 多选：批量部署，结束后统一提示重启
        var preview = string.Join("\n", targets.Take(8).Select(e => "• " + e.DisplayName + "  (" + e.AppId + ")"));
        if (targets.Count > 8) preview += $"\n• …等共 {targets.Count} 个";
        if (MessageBox.Show(this, $"将批量部署 {targets.Count} 个游戏到 Steam 解锁：\n\n{preview}\n\n继续？",
                "批量部署", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        int ok = 0, fail = 0;
        UseWaitCursor = true;
        try
        {
            foreach (var e in targets)
            {
                if (AppBusy(e.AppId)) { Log("⚠ " + e.AppId + " 正在处理中，跳过。", LogKind.Warn); continue; }
                try
                {
                    var r = store.Deploy(e);
                    ok++;
                    Log($"✓ 已部署 {e.DisplayName}（{e.AppId}，{r.Files} 个文件，登记 {Math.Max(r.DbRows, 0)} 行）", LogKind.Ok);
                }
                catch (Exception ex)
                {
                    fail++;
                    Log("✕ " + e.DisplayName + " 部署失败: " + ex.Message, LogKind.Err);
                }
            }
            Log($"✓ 批量部署完成：成功 {ok}，失败 {fail}。", ok > 0 ? LogKind.Ok : LogKind.Err);
            RefreshAll();
        }
        finally { UseWaitCursor = false; }
        if (ok > 0)
            await PromptSteamRestartAsync($"批量部署完成（成功 {ok} 个）。Steam 需要重启后才会看到新的解锁内容。");
    }

    private async Task RestoreSelectedAsync()
    {
        var selected = SelectedMany();

        // 多选：批量还原已部署游戏
        if (selected.Count > 1)
        {
            var targets = selected.Where(e => e.Deployed).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show(this, "选中的游戏里没有已部署的。", "批量还原", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var preview = string.Join("\n", targets.Take(8).Select(e => "• " + e.DisplayName + "  (" + e.AppId + ")"));
            if (targets.Count > 8) preview += $"\n• …等共 {targets.Count} 个";
            if (MessageBox.Show(this,
                    $"将把以下 {targets.Count} 个已部署游戏还原成未破解状态：\n\n{preview}\n\n继续？",
                    "批量还原", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            int ok = 0, fail = 0, files = 0, rows = 0;
            UseWaitCursor = true;
            try
            {
                foreach (var e in targets)
                {
                    try
                    {
                        var r = store.Restore(e, store.S.CleanDepotCache, store.S.CleanAppIdsDb);
                        ok++;
                        files += r.LuaDeleted + r.ManifestsDeleted;
                        rows += r.DbRowsDeleted;
                        Log($"✓ 已还原 {e.DisplayName}（{e.AppId}）", LogKind.Ok);
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        Log("✕ " + e.DisplayName + " 还原失败: " + ex.Message, LogKind.Err);
                    }
                }
                Log($"✓ 批量还原完成：{ok} 个，删除文件 {files} 个，清理登记 {rows} 行" +
                    (fail > 0 ? $"，失败 {fail}" : ""), ok > 0 ? LogKind.Ok : LogKind.Err);
                RefreshAll();
            }
            finally { UseWaitCursor = false; }
            if (ok > 0)
                await PromptSteamRestartAsync($"批量还原完成（{ok} 个）。Steam 重启后这些游戏恢复未破解状态。");
            return;
        }

        // 单选：原有流程
        var e1 = Selected();
        if (e1 == null) return;

        var dcFiles = store.DepotCacheFiles(e1);
        var dbIds = store.RegisteredDbIds(e1);
        string msg = $"将把「{e1.DisplayName}」还原成未破解状态：\n\n" +
                     (e1.Deployed ? "• 删除 Steam 注册 Lua:  " + Path.GetFileName(e1.DeployedLuaPath) + "\n" : "") +
                     (store.S.CleanDepotCache && dcFiles.Count > 0 ? "• 删除 depotcache 清单 " + dcFiles.Count + " 个\n" : "") +
                     (store.S.CleanAppIdsDb && dbIds.Count > 0 ? "• 清理 appids.db 登记 " + dbIds.Count + " 行\n" : "") +
                     "\n继续？";
        if (MessageBox.Show(this, msg, "还原未破解", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        try
        {
            var r = store.Restore(e1, store.S.CleanDepotCache, store.S.CleanAppIdsDb);
            Log($"✓ 已还原 {e1.DisplayName}（{e1.AppId}）：Lua {r.LuaDeleted} · 清单 {r.ManifestsDeleted} · 登记 {r.DbRowsDeleted}" +
                (r.DbErrors > 0 ? " · ⚠ appids.db 写入失败" : ""), LogKind.Ok);
            RefreshAll();
            await PromptSteamRestartAsync("还原完成。Steam 重启后该游戏恢复为未破解状态。");
        }
        catch (Exception ex)
        {
            Log("✕ 还原失败: " + ex.Message, LogKind.Err);
            MessageBox.Show(this, "还原失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task RestoreAllAsync()
    {
        var deployed = entries.Where(e => e.Deployed).ToList();
        if (deployed.Count == 0)
        {
            MessageBox.Show(this, "当前没有已部署的游戏。", "还原全部", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var preview = string.Join("\n", deployed.Take(8).Select(e => "• " + e.DisplayName + "  (" + e.AppId + ")"));
        if (deployed.Count > 8) preview += "\n• …等共 " + deployed.Count + " 个";
        if (MessageBox.Show(this,
                "将把以下所有已部署游戏还原成未破解状态（删除 stplug-in Lua、depotcache 清单、appids.db 登记）：\n\n" +
                preview + "\n\n确定继续？",
                "还原全部", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        int files = 0, rows = 0, fails = 0;
        foreach (var e in deployed)
        {
            try
            {
                var r = store.Restore(e, store.S.CleanDepotCache, store.S.CleanAppIdsDb);
                files += r.LuaDeleted + r.ManifestsDeleted;
                rows += r.DbRowsDeleted;
                fails += r.DbErrors;
            }
            catch (Exception ex)
            {
                Log("✕ " + e.AppId + " 还原失败: " + ex.Message, LogKind.Err);
            }
        }
        Log($"✓ 批量还原完成：{deployed.Count} 个游戏，删除文件 {files} 个，清理登记 {rows} 行" +
            (fails > 0 ? "（" + fails + " 个数据库错误）" : ""), LogKind.Ok);
        RefreshAll();
        await PromptSteamRestartAsync("批量还原完成。Steam 重启后这些游戏恢复为未破解状态。");
    }

    private void DeleteSourceLua()
    {
        var targets = SelectedMany().Where(e => e.SourceLuaExists).ToList();
        if (targets.Count == 0) return;
        string preview = string.Join("\n", targets.Take(12).Select(e => "• " + Path.Combine(e.Folder, e.AppId + ".lua")));
        if (targets.Count > 12) preview += $"\n… 等共 {targets.Count} 个";
        if (MessageBox.Show(this, $"将 {targets.Count} 个解锁 Lua 移入回收站（可恢复）：\n" + preview,
                "删除 Lua", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        int ok = 0, fail = 0;
        foreach (var e in targets)
        {
            string lua = Path.Combine(e.Folder, e.AppId + ".lua");
            if (Native.RecycleDelete(lua))
            {
                ok++;
                Log("✓ 已删除 " + lua + "（回收站）", LogKind.Ok);
                if (e.Deployed)
                    Log("  提示: Steam 中仍有已部署副本，可用【还原未破解】移除。", LogKind.Warn);
            }
            else fail++;
        }
        if (fail > 0) Log($"✕ {fail} 个删除失败（可能被占用）", LogKind.Err);
        if (ok > 0) { Log($"== 批量删除完成: 成功 {ok}，失败 {fail}。", LogKind.Info); RefreshAll(); }
    }

    private void DeleteGameFolder()
    {
        var targets = SelectedMany().Where(e => e.FolderExists).ToList();
        if (targets.Count == 0) return;
        string preview = string.Join("\n", targets.Take(12).Select(e => "• " + e.Folder));
        if (targets.Count > 12) preview += $"\n… 等共 {targets.Count} 个";
        if (MessageBox.Show(this, $"将 {targets.Count} 个清单文件夹移入回收站（可恢复）：\n" + preview,
                "删除清单文件夹", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        int ok = 0, fail = 0;
        foreach (var e in targets)
        {
            if (Native.RecycleDelete(e.Folder))
            {
                ok++;
                Log("✓ 已删除 " + e.Folder + "（回收站）", LogKind.Ok);
            }
            else fail++;
        }
        if (fail > 0) Log($"✕ {fail} 个删除失败（可能被占用）", LogKind.Err);
        if (ok > 0) Log($"== 批量删除完成: 成功 {ok}，失败 {fail}。", LogKind.Info);
        if (ok > 0) RefreshAll();
    }

    private void RenameSelected()
    {
        var e = Selected();
        if (e == null) return;
        string name = InputDialog.Show(this, "重命名", $"设置 AppID {e.AppId} 的显示名（留空恢复默认）:", e.CustomName ?? "");
        if (name == null) return;
        name = name.Trim();
        if (!store.Records.TryGetValue(e.AppId, out var rec))
        {
            rec = new GameRecord { AppId = e.AppId, FetchedName = e.FetchedName };
            store.Records[e.AppId] = rec;
        }
        rec.Name = name == "" ? null : name;
        store.SaveRecords();
        Log("✓ " + e.AppId + " 显示名 → " + (name == "" ? "（默认）" : name), LogKind.Ok);
        RefreshAll();
    }

    private async Task FetchSelectedNameAsync()
    {
        var e = Selected();
        if (e == null || fetchingNames) return;
        fetchingNames = true;
        UpdateDetails();
        try
        {
            Log("联网抓取 " + e.AppId + " 的游戏名…", LogKind.Info);
            string name = await Store.FetchGameNameAsync(e.AppId, store.ProxyEff);
            if (name == null)
            {
                Log("✕ 未获取到 " + e.AppId + " 的游戏名（可检查设置里的代理）", LogKind.Warn);
            }
            else
            {
                if (!store.Records.TryGetValue(e.AppId, out var rec))
                {
                    rec = new GameRecord { AppId = e.AppId };
                    store.Records[e.AppId] = rec;
                }
                rec.FetchedName = name;
                store.SaveRecords();
                Log("✓ " + e.AppId + " → " + name, LogKind.Ok);
                RefreshAll();
            }
        }
        finally
        {
            fetchingNames = false;
            UpdateDetails();
        }
    }

    private async Task FetchMissingNamesAsync(bool silent)
    {
        if (fetchingNames) return;
        var missing = entries.Where(e =>
            string.IsNullOrWhiteSpace(e.CustomName) && string.IsNullOrWhiteSpace(e.FetchedName)).ToList();
        if (missing.Count == 0)
        {
            if (!silent) MessageBox.Show(this, "所有游戏都已有名字。", "抓取名字", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        fetchingNames = true;
        UpdateDetails();
        if (!silent) Log("开始抓取 " + missing.Count + " 个缺失游戏名…", LogKind.Info);
        int ok = 0;
        foreach (var e in missing)
        {
            string name = null;
            try { name = await Store.FetchGameNameAsync(e.AppId, store.ProxyEff); } catch { }
            if (name != null)
            {
                ok++;
                if (!store.Records.TryGetValue(e.AppId, out var rec))
                {
                    rec = new GameRecord { AppId = e.AppId };
                    store.Records[e.AppId] = rec;
                }
                rec.FetchedName = name;
                store.SaveRecords();
                Log("✓ " + e.AppId + " → " + name, LogKind.Ok);
                RefreshAll();
            }
            await Task.Delay(300);
        }
        fetchingNames = false;
        UpdateDetails();
        Log($"游戏名抓取完成：成功 {ok} / {missing.Count}（未命中的多为已下架或子内容）", ok > 0 ? LogKind.Ok : LogKind.Warn);
    }

    private void ShowOrphans()
    {
        var ids = store.OrphanDbIds();
        if (ids.Count == 0)
        {
            MessageBox.Show(this, "appids.db 中没有孤儿登记项 —— 所有登记都有对应的解锁 Lua 覆盖。",
                "孤儿登记", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var d = new OrphanDialog(store, ids);
        d.ShowDialog(this);
        RefreshAll();
    }

    /// <summary>重新从 Steam 提取选中游戏的最新清单（写回原文件夹，相当于提取版的重新拉取）。</summary>
    private async Task ReExtractSelectedAsync()
    {
        var e = Selected();
        if (e == null || !e.FolderExists) return;
        if (AppBusy(e.AppId)) { Log(e.AppId + " 正在处理中，不重复发起。", LogKind.Warn); return; }
        PullBegin(e.AppId);
        try
        {
            Log($"== 从 Steam 重新提取 {e.DisplayName}（{e.AppId}）的最新清单…", LogKind.Info);
            var r = await SteamExtractor.Default.ExtractAsync(e.AppId, store.S.GamerToolDir, CancellationToken.None,
                (t, k) => Log(t, k), existingDir: e.Folder);
            Log($"✓ 重新提取完成（{r.Files} 个文件）—— 重新【部署】一次即可更新到最新版本。" +
                (r.FailedDepots.Count > 0 ? $" ⚠ {r.FailedDepots.Count} 个 depot 失败。" : ""), r.FailedDepots.Count > 0 ? LogKind.Warn : LogKind.Ok);
        }
        catch (NeedsLoginException)
        {
            Log("⚠ 尚未登录 Steam —— 打开【清单收集】登录一次即可。", LogKind.Warn);
        }
        catch (Exception ex)
        {
            Log("✕ 重新提取失败: " + ex.Message, LogKind.Err);
        }
        finally
        {
            PullEnd(e.AppId);
            RefreshAll();
        }
    }

    private void ShowCollector()
    {
        using var d = new CollectorDialog(store)
        {
            OnExtracted = (appid, dir) =>
            {
                Log($"✓ 清单提取完成: {dir} —— 可部署，也可在【清单收集】里上传。", LogKind.Ok);
                RefreshAll();
            },
            OnUploadDone = (ok, fail) =>
                Log($"清单收集上传结束: 成功 {ok}，失败/冲突 {fail}。" +
                    (ok > 0 ? $"分支见 github.com/{Collector.Owner}/{Collector.Repo}" : ""), ok > 0 ? LogKind.Ok : LogKind.Warn),
        };
        d.ShowDialog(this);
    }

    /// <summary>把选中游戏的本地清单直接上传到收集库（不经收集对话框扫描）。</summary>
    private async Task UploadSelectedToCollectAsync()
    {
        var e = Selected();
        if (e == null || !e.FolderExists) return;
        if (Collector.UploadToken == "")
        {
            MessageBox.Show(this,
                "当前构建没有内置上传令牌。\n\n维护者按 Secrets.cs.example 配好令牌重新编译后即可上传。",
                "上传清单", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var set = new Collector.CollectSet
        {
            AppId = e.AppId,
            Recognized = true,
            Dir = e.Folder,
            DisplayName = e.DisplayName,
            Manifests = e.LocalManifests.ToList(),
            VdfLocal = new[] { "Key.vdf", "config.vdf" }
                .Select(n => Path.Combine(e.Folder, n))
                .FirstOrDefault(File.Exists),
            HasLua = e.SourceLuaExists,
        };
        if (set.Manifests.Count == 0 && set.VdfLocal == null)
        {
            MessageBox.Show(this, "该文件夹里没有清单和 Key.vdf，无法上传。\n请先拉取或提取。", "上传清单", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (MessageBox.Show(this,
                $"将把「{e.DisplayName}」（{e.AppId}）上传到 {Collector.RepoSlug}。\n已有分支只提交差异，不删除远端文件。\n\n继续？",
                "上传清单", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        btnUploadCollect.Enabled = false;
        try
        {
            await Collector.EnsureRepoAsync(store.ProxyEff);
            var r = await Collector.UploadSetAsync(store, set, t => Log("  " + t, LogKind.Tool), CancellationToken.None);
            if (r.Skipped)
                Log($"✓ {e.DisplayName} 远端已是最新，无需提交。", LogKind.Ok);
            else
                Log($"✓ 已上传 {e.DisplayName}：{r.UploadedFiles} 个文件，commit {r.CommitSha}。", LogKind.Ok);
        }
        catch (Collector.ApiException aex) when (aex.Status == 422)
        {
            Log($"⚠ {e.AppId} 分支在期间被他人更新（冲突），未覆盖；稍后重试。", LogKind.Warn);
        }
        catch (Exception ex)
        {
            Log("✕ 上传失败: " + ex.Message, LogKind.Err);
        }
        finally
        {
            btnUploadCollect.Enabled = true;
            UpdateDetails();
        }
    }

    /// <summary>把选中游戏（支持多选）的本地清单打包导出成一个 .gtm 清单包文件。</summary>
    private async Task ExportPackAsync()
    {
        var targets = SelectedMany().Where(e => e.FolderExists && (e.LocalManifests.Count > 0 || e.SourceLuaExists)).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show(this, "选中的游戏没有可导出的本地清单。\n需要清单文件夹里至少有 清单 / Key.vdf / 解锁 Lua 之一。",
                "导出清单文件", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var preview = string.Join("\n", targets.Take(8).Select(e => "• " + e.DisplayName + "  (" + e.AppId + ")"));
        if (targets.Count > 8) preview += $"\n• …等共 {targets.Count} 个";
        if (MessageBox.Show(this,
                $"将把 {targets.Count} 个游戏的本地清单打包成一个清单包文件（.gtm）：\n\n{preview}\n\n" +
                "清单 / Key.vdf / 解锁 Lua 会一起打进这一个文件；缺解锁 Lua 的会自动补生成。\n" +
                "对方在【更多 ▾ → 导入清单文件】选择这个文件（或直接拖进主窗口）即可导入部署。\n\n继续？",
                "导出清单文件", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        using var dlg = new SaveFileDialog
        {
            Title = "导出清单包",
            Filter = "GamerTool 清单包 (*.gtm)|*.gtm",
            FileName = "GamerTool清单包_" + DateTime.Now.ToString("yyyyMMdd") + ".gtm",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        btnExportPack.Enabled = false;
        UseWaitCursor = true;
        try
        {
            var sources = targets.Select(e => new ManifestPack.ExportSource { AppId = e.AppId, Name = e.DisplayName, Dir = e.Folder }).ToList();
            var res = await Task.Run(() => ManifestPack.Export(sources, dlg.FileName, t => Log(t, LogKind.Tool), CancellationToken.None));
            Log($"✓ 清单包已导出: {dlg.FileName}", LogKind.Ok);
            Log($"  共 {res.Games} 个游戏 · {res.Files} 个文件 · {ManifestPack.FmtBytes(res.Bytes)}" +
                (res.SkippedEmpty > 0 ? $"（另有 {res.SkippedEmpty} 个空文件夹被跳过）" : ""), LogKind.Info);
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + dlg.FileName + "\"") { UseShellExecute = true }); } catch { }
        }
        catch (OperationCanceledException) { Log("已取消导出。", LogKind.Warn); }
        catch (Exception ex)
        {
            Log("✕ 导出失败: " + ex.Message, LogKind.Err);
            MessageBox.Show(this, "导出失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
            UpdateDetails();
        }
    }

    /// <summary>导入 .gtm 清单包：预览确认 → 落盘为 GamerTool 目录下的 [AppID] 文件夹。</summary>
    private async Task ImportPackAsync(string packPath)
    {
        if (busyPack) return;
        busyPack = true;
        try
        {
            ManifestPack.PackInfo info;
            try { info = ManifestPack.Inspect(packPath); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法读取清单包：\n" + packPath + "\n\n" + ex.Message,
                    "导入清单文件", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (info.Games.Count == 0)
            {
                MessageBox.Show(this, "这个清单包里没有游戏。", "导入清单文件", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            bool proceed = false, overwrite = false;
            using (var d = new ImportPackDialog(store, info))
            {
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    overwrite = d.Overwrite;
                    proceed = true;
                }
            }
            if (!proceed) return;

            UseWaitCursor = true;
            var res = await Task.Run(() => ManifestPack.Import(packPath, store.S.GamerToolDir, overwrite, t => Log(t, LogKind.Tool), CancellationToken.None));

            // 包内游戏名记入 games.json，导入后列表直接显示名字
            bool dirty = false;
            foreach (var g in info.Games)
            {
                if (!store.Records.TryGetValue(g.AppId, out var rec))
                {
                    rec = new GameRecord { AppId = g.AppId };
                    store.Records[g.AppId] = rec;
                }
                if (rec.FetchedName == null && !string.IsNullOrWhiteSpace(g.Name)) { rec.FetchedName = g.Name; dirty = true; }
            }
            if (dirty) store.SaveRecords();

            Log($"✓ 清单包导入完成：新导入 {res.Imported} 个游戏（{res.Files} 个文件，{ManifestPack.FmtBytes(res.Bytes)}）" +
                (res.Skipped > 0 ? $"，已存在跳过 {res.Skipped} 个" : "") + "。", res.Imported > 0 ? LogKind.Ok : LogKind.Warn);
            if (res.Imported > 0)
                Log("提示: 选中导入的游戏点【部署到 Steam 解锁】即可注册。", LogKind.Warn);
            RefreshAll();
        }
        catch (Exception ex)
        {
            Log("✕ 导入失败: " + ex.Message, LogKind.Err);
            MessageBox.Show(this, "导入失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
            busyPack = false;
        }
    }

    /// <summary>
    /// 后台加载「已拥有 ∪ 家庭共享」集合：有本机凭据才静默续登 Steam（不打扰登录），
    /// 授权列表 ∪ 本机已安装清单（家庭共享的游戏装了才有），完成后状态列标「已拥有」；
    /// 同时区分「本人购买/入库」（筛选与详情里的正版判断）。
    /// </summary>
    private async Task LoadOwnedAsync()
    {
        try
        {
            if (SteamAuthStore.Load() == null) return;
            await SteamExtractor.Default.EnsureLoggedOnAsync(CancellationToken.None, null);
            var (owned, purchased) = await SteamExtractor.Default.GetLicenseAppsAsync(CancellationToken.None, null);
            var set = new HashSet<long>(owned.Select(i => (long)i));
            var mine = new HashSet<long>(purchased.Select(i => (long)i));
            foreach (var id in Store.GetInstalledAppIds(store.SteamDirEff))
            {
                // 曾被本工具部署过的（games.json 有部署痕迹）＝ SteamTools 破解下载的产物，appmanifest 不能当「已拥有」证据；
                // 本机已安装不算「本人购买」—— 破解下载的也会装进库
                bool unlockedBefore = store.Records.TryGetValue(id, out var r) && r.DeployedAt != null;
                if (!unlockedBefore) set.Add(id);
            }
            ownedApps = set;
            purchasedApps = mine;
            foreach (var e in entries)
            {
                e.Owned = ownedApps.Contains(e.AppId);
                e.Purchased = mine.Contains(e.AppId);
            }
            Log($"✓ Steam 授权对比完成：已拥有/家庭共享 {set.Count} 个（其中本人购买/入库 {mine.Count} 个），状态列已标「已拥有」。", LogKind.Ok);
            // 续登/取列表的 await 可能落在线程池线程上 —— 碰控件必须回 UI 线程
            if (IsHandleCreated && InvokeRequired) BeginInvoke((Action)(() => { repaintFilters(); RebuildGrid(); UpdateDetails(); }));
            else { repaintFilters(); RebuildGrid(); UpdateDetails(); }
        }
        catch (Exception ex)
        {
            Log("⚠ Steam 授权对比失败（不影响其他功能）: " + ex.Message, LogKind.Warn);
        }
    }

    private void ShowSettings()
    {
        try
        {
            using var d = new SettingsDialog(store);
            if (d.ShowDialog(this) == DialogResult.OK)
            {
                RefreshAll(keepSelection: false);
                Log("设置已保存。", LogKind.Ok);
            }
        }
        catch (Exception ex)
        {
            Log("✕ 打开设置失败: " + ex.Message + "\n" + ex.StackTrace, LogKind.Err);
            MessageBox.Show(this, "打开设置失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task PromptSteamRestartAsync(string reason)
    {
        if (!Store.SteamRunning)
        {
            // 兜底：Steam 没在跑也要把整套按序拉起来（SteamTools 先就绪再开 Steam），部署完即可直接游玩
            Log("Steam 当前未运行 —— 兜底启动：先 SteamTools 后 Steam。", LogKind.Info);
            UseWaitCursor = true;
            try
            {
                if (Store.SteamToolsInstalled)
                {
                    if (Store.SteamToolsRunning)
                        Log("SteamTools 已在运行。", LogKind.Info);
                    else
                    {
                        Log("启动 SteamTools 并等它就绪…", LogKind.Info);
                        Store.StartSteamTools(Store.SteamToolsExe);
                        for (int i = 0; i < 20 && !Store.SteamToolsRunning; i++) await Task.Delay(500);
                        await Task.Delay(3500); // 给注入服务初始化时间
                    }
                }
                else
                    Log("⚠ 未检测到 SteamTools，仅启动 Steam（解锁依赖 SteamTools 运行）。", LogKind.Warn);

                Log("启动 Steam…", LogKind.Info);
                Store.StartSteam(store.SteamDirEff);
                Log("✓ 已启动 Steam。", LogKind.Ok);
            }
            finally { UseWaitCursor = false; }
            return;
        }
        if (MessageBox.Show(this, reason + "\n\n是否现在重启 Steam？（将等待 Steam 完全退出后自动重新启动）\n若重启后仍未解锁，请确认 SteamTools 正在运行，再重启一次 Steam。",
                "重启 Steam", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            Log("提示: 请稍后手动重启 Steam 使更改生效。", LogKind.Warn);
            return;
        }
        UseWaitCursor = true;
        try
        {
            Log("1/4 正在请求 Steam 退出…", LogKind.Info);
            bool ok = await Store.ShutdownSteamAsync(store.SteamDirEff);
            if (!ok)
            {
                Log("Steam 未在期限内正常退出，强制结束 steam.exe。", LogKind.Warn);
                Store.KillSteam();
                await Task.Delay(1500);
            }

            // 按正确顺序重启整套：SteamTools 必须先于 Steam 就绪，否则授权查询赶不上就会"破解失效"
            int cacheCleaned = Store.CleanSteamLicenseCache(store.SteamDirEff);
            if (cacheCleaned > 0)
                Log($"✓ 已清理 Steam 授权缓存 {cacheCleaned} 个文件（强制下次启动重新查询授权，杜绝轮流失败）", LogKind.Ok);

            if (Store.SteamToolsInstalled)
            {
                if (Store.SteamToolsRunning)
                {
                    Log("2/4 正在退出 SteamTools…", LogKind.Info);
                    await Store.KillSteamToolsAsync();
                }
                Log("3/4 先启动 SteamTools，等它就绪…", LogKind.Info);
                Store.StartSteamTools(Store.SteamToolsExe);
                for (int i = 0; i < 20 && !Store.SteamToolsRunning; i++) await Task.Delay(500);
                await Task.Delay(3500); // 给注入服务初始化时间
            }
            else
            {
                Log("⚠ 未检测到 SteamTools，仅重启 Steam（解锁依赖 SteamTools 运行）。", LogKind.Warn);
            }

            Log("4/4 启动 Steam…", LogKind.Info);
            Store.StartSteam(store.SteamDirEff);
            Log("✓ 重启完成：SteamTools 已先于 Steam 就绪。若仍未解锁，请再重启一次 Steam。", LogKind.Ok);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    // ================= 自动更新 =================
    /// <summary>检查 GitHub 最新 Release:silent=启动静默检查(仅发现新版才提示);非 silent=菜单手动检查。</summary>
    async Task CheckUpdateAsync(bool silent)
    {
        Updater.ReleaseInfo rel;
        try
        {
            UseWaitCursor = silent ? false : true;
            rel = await Updater.CheckAsync(store.ProxyEff, CancellationToken.None);
        }
        catch (Exception ex)
        {
            if (!silent) MessageBox.Show(this, "检查更新失败:" + ex.Message, "检查更新",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Log("⚠ 检查更新失败(不影响使用):" + ex.Message, LogKind.Warn);
            return;
        }
        finally { UseWaitCursor = false; }

        if (!rel.IsNewer)
        {
            if (!silent)
                MessageBox.Show(this, $"已是最新版本 v{Updater.Current.ToString(3)} ✓", "检查更新",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // 用户跳过过该版本 → 只写日志不再弹窗
        if (store.S.SkippedUpdateTag == rel.Tag)
        {
            Log($"ℹ 有新版本 v{rel.Version}(你曾选择跳过)。【更多 ▾ → 检查更新】可随时升级。", LogKind.Info);
            return;
        }

        Log($"🎉 发现新版本 v{rel.Version}(当前 v{Updater.Current.ToString(3)}),【更多 ▾ → 检查更新】可升级。", LogKind.Ok);

        if (!silent)
        {
            UpdateDialog.ShowUpdate(this, store, rel);
            return;
        }

        var r = MessageBox.Show(this,
            $"发现新版本 v{rel.Version}(当前 v{Updater.Current.ToString(3)})\n\n" +
            Updater.NotesExcerpt(rel.Notes, 4) + "\n\n" +
            $"【是】立即更新   【否】下次再说   【取消】跳过 v{rel.Version}(不再提醒)",
            "发现新版本", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
        if (r == DialogResult.Yes)
            UpdateDialog.ShowUpdate(this, store, rel);
        else if (r == DialogResult.Cancel)
        {
            store.S.SkippedUpdateTag = rel.Tag;
            store.SaveSettings();
        }
    }
}

public enum LogKind { Info, Ok, Warn, Err, Tool }
