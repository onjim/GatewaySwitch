using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace YuanxinGateway
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = "YuanxinGateway.SingleInstance";

        [STAThread]
        private static void Main(string[] args)
        {
            bool startMinimized = false;
            if (args != null && args.Length > 0)
            {
                foreach (string arg in args)
                {
                    if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arg, "-minimized", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arg, "/minimized", StringComparison.OrdinalIgnoreCase))
                    {
                        startMinimized = true;
                        break;
                    }
                }
            }

            bool createdNew;
            using (Mutex instanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (!startMinimized)
                    {
                        MainForm.SignalExistingInstance();
                    }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(startMinimized));
            }
        }
    }

    internal sealed class MainForm : Form
    {


        private readonly Color backgroundColor = Color.FromArgb(16, 19, 26);
        private readonly Color cardColor = Color.FromArgb(29, 32, 39);
        private readonly Color cardBorderColor = Color.FromArgb(66, 71, 84);
        private readonly Color primaryColor = Color.FromArgb(173, 198, 255);
        private readonly Color primaryDimColor = Color.FromArgb(77, 142, 255);
        private readonly Color textColor = Color.FromArgb(225, 226, 236);
        private readonly Color mutedTextColor = Color.FromArgb(194, 198, 214);
        private readonly Color dangerColor = Color.FromArgb(255, 180, 171);
        private readonly Color successColor = Color.FromArgb(72, 224, 146);
        private readonly Color warningColor = Color.FromArgb(255, 183, 134);

        private readonly Label titleLabel;
        private readonly Label helperLabel;
        private readonly Button powerButton;
        private readonly Label routeStateLabel;
        private readonly Panel cardPanel;
        private readonly Label cardTitleLabel;
        private readonly Label connectionBadgeLabel;
        private readonly Label gatewayCaptionLabel;
        private readonly Label gatewayValueLabel;
        private readonly Label detailLabel;
        private readonly Panel progressTrack;
        private readonly Panel progressFill;
        private readonly Button testButton;
        private readonly System.Windows.Forms.Timer refreshTimer;
        private readonly NotifyIcon trayIcon;
        private readonly ContextMenuStrip trayMenu;
        private readonly ToolStripMenuItem trayToggleMenuItem;
        private Icon activeTrayIcon;
        private Icon inactiveTrayIcon;
        private bool? trayIconShowsActive;
        private readonly IGatewayOperations gatewayOperations;
        private readonly Action<string> showOperationError;

        private const int BaseClientWidth = 440;
        private const int BaseClientHeight = 620;
        private const int BaseProgressWidth = 328;
        private const int ReferenceScreenWidth = 1920;
        private const int ReferenceScreenHeight = 1080;

        private bool enabledByApp;
        private bool allowExit;
        private bool isProcessing;
        private System.Windows.Forms.Timer loadingTimer;
        private string loadingBaseText;
        private int loadingDotCount;
        private bool userManuallyDisabled;
        private string lastSsid;
        private string pendingSsid;
        private DateTime pendingSsidSince;
        private DateTime lastObservationAt;
        private DateTime nextAutoAttempt;
        private int autoFailureCount;
        private int gatewayHealthFailureCount;
        private DateTime nextHealthCheck;
        private string lastNetworkKey;
        private bool isRefreshing;
        private Task<NetworkSnapshot> snapshotReadTask;
        private bool isTesting;
        private bool isClosing;
        private bool exitRequested;
        private bool exitFlowActive;
        private bool hasOriginalConfig;
        private bool hasValidNetworkState;
        private bool hasRouteDrift;
        private WifiConfig observedNetwork;
        private NetworkSnapshot latestSnapshot;
        private bool isWaitingNetworkStabilize;
        private float dpiScale = 1F;
        private int progressDesignWidth;
        private readonly Button settingsButton;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private const int WM_SETICON = 0x0080;
        private static readonly IntPtr IconSmall = new IntPtr(0);
        private static readonly IntPtr IconBig = new IntPtr(1);
        private static readonly int ShowExistingInstanceMessage = RegisterWindowMessage("YuanxinGateway.ShowExistingInstance");
        private static readonly IntPtr HwndBroadcast = new IntPtr(0xffff);
        private readonly bool startMinimized;
        private bool hasShownOnce;

        public MainForm() : this(false)
        {
        }

        public MainForm(bool startMinimized) : this(new SystemGatewayOperations(), null, startMinimized)
        {
        }

        internal MainForm(IGatewayOperations operations, Action<string> errorHandler) : this(operations, errorHandler, false)
        {
        }

        internal MainForm(IGatewayOperations operations, Action<string> errorHandler, bool startMinimized)
        {
            this.startMinimized = startMinimized;
            gatewayOperations = operations ?? throw new ArgumentNullException(nameof(operations));
            showOperationError = errorHandler ?? (message => MessageBox.Show(this, message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error));
            Text = "元信旁路由";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(BaseClientWidth, BaseClientHeight);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            ShowInTaskbar = true;
            BackColor = backgroundColor;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            TrySetAppIcon();
            SuspendLayout();

            trayMenu = new ContextMenuStrip();
            trayToggleMenuItem = new ToolStripMenuItem("启用旁路由", null, TrayToggleMenuItem_Click);
            trayMenu.Items.Add(trayToggleMenuItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("显示主窗口", null, ShowMainWindowMenuItem_Click);
            trayMenu.Items.Add("退出", null, ExitMenuItem_Click);

            trayIcon = new NotifyIcon();
            trayIcon.Text = "元信旁路由 - 未启用";
            trayIcon.Icon = inactiveTrayIcon ?? activeTrayIcon ?? Icon;
            trayIcon.Visible = true;
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.DoubleClick += TrayIcon_DoubleClick;

            titleLabel = new Label();
            titleLabel.AutoSize = false;
            titleLabel.Text = "元信旁路由";
            titleLabel.Font = new Font("Microsoft YaHei UI", 18F, FontStyle.Bold);
            titleLabel.ForeColor = primaryColor;
            titleLabel.Location = new Point(28, 24);
            titleLabel.Size = new Size(220, 36);
            titleLabel.AutoEllipsis = true;

            settingsButton = new Button();
            settingsButton.FlatStyle = FlatStyle.Flat;
            settingsButton.FlatAppearance.BorderSize = 0;
            settingsButton.Text = string.Empty;
            settingsButton.ForeColor = mutedTextColor;
            settingsButton.Location = new Point(370, 24);
            settingsButton.Size = new Size(40, 36);
            settingsButton.UseVisualStyleBackColor = false;
            settingsButton.Cursor = Cursors.Hand;
            settingsButton.Paint += SettingsButton_Paint;
            settingsButton.Click += SettingsButton_Click;

            helperLabel = new Label();
            helperLabel.AutoSize = false;
            helperLabel.Text = "无线 / 有线网关助手";
            helperLabel.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            helperLabel.ForeColor = mutedTextColor;
            helperLabel.Location = new Point(30, 58);
            helperLabel.Size = new Size(180, 22);
            helperLabel.AutoEllipsis = true;

            powerButton = new Button();
            powerButton.FlatStyle = FlatStyle.Flat;
            powerButton.FlatAppearance.BorderSize = 0;
            powerButton.Location = new Point(130, 122);
            powerButton.Size = new Size(180, 180);
            powerButton.Text = string.Empty;
            powerButton.UseVisualStyleBackColor = false;
            powerButton.Cursor = Cursors.Hand;
            powerButton.Paint += PowerButton_Paint;
            powerButton.Click += PowerButton_Click;
            powerButton.SizeChanged += (sender, args) => ApplyCircleRegion(powerButton);
            ApplyCircleRegion(powerButton);

            routeStateLabel = new Label();
            routeStateLabel.AutoSize = false;
            routeStateLabel.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            routeStateLabel.ForeColor = mutedTextColor;
            routeStateLabel.TextAlign = ContentAlignment.MiddleCenter;
            routeStateLabel.Location = new Point(40, 318);
            routeStateLabel.Size = new Size(360, 30);
            routeStateLabel.AutoEllipsis = true;

            cardPanel = new Panel();
            cardPanel.BackColor = cardColor;
            cardPanel.Location = new Point(30, 382);
            cardPanel.Size = new Size(380, 190);
            cardPanel.Paint += CardPanel_Paint;
            cardPanel.SizeChanged += (sender, args) => ApplyRoundedRegion(cardPanel, ScaleInt(22));
            ApplyRoundedRegion(cardPanel, ScaleInt(22));
            cardPanel.SuspendLayout();

            cardTitleLabel = new Label();
            cardTitleLabel.AutoSize = false;
            cardTitleLabel.Text = "网络诊断";
            cardTitleLabel.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            cardTitleLabel.ForeColor = textColor;
            cardTitleLabel.Location = new Point(22, 20);
            cardTitleLabel.Size = new Size(150, 30);
            cardTitleLabel.AutoEllipsis = true;

            connectionBadgeLabel = new Label();
            connectionBadgeLabel.AutoSize = false;
            connectionBadgeLabel.Text = "未测试";
            connectionBadgeLabel.TextAlign = ContentAlignment.MiddleCenter;
            connectionBadgeLabel.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold);
            connectionBadgeLabel.ForeColor = mutedTextColor;
            connectionBadgeLabel.BackColor = Color.FromArgb(50, 53, 60);
            connectionBadgeLabel.Location = new Point(264, 22);
            connectionBadgeLabel.Size = new Size(88, 24);
            connectionBadgeLabel.SizeChanged += (sender, args) => ApplyRoundedRegion(connectionBadgeLabel, ScaleInt(12));
            ApplyRoundedRegion(connectionBadgeLabel, ScaleInt(12));

            gatewayCaptionLabel = new Label();
            gatewayCaptionLabel.AutoSize = false;
            gatewayCaptionLabel.Text = "GPT 延迟:";
            gatewayCaptionLabel.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            gatewayCaptionLabel.ForeColor = Color.FromArgb(140, 144, 159);
            gatewayCaptionLabel.Location = new Point(24, 66);
            gatewayCaptionLabel.Size = new Size(120, 24);
            gatewayCaptionLabel.AutoEllipsis = true;

            gatewayValueLabel = new Label();
            gatewayValueLabel.AutoSize = false;
            gatewayValueLabel.Text = "--s";
            gatewayValueLabel.Font = new Font("Microsoft YaHei UI", 21F, FontStyle.Bold);
            gatewayValueLabel.ForeColor = primaryColor;
            gatewayValueLabel.TextAlign = ContentAlignment.MiddleRight;
            gatewayValueLabel.Location = new Point(190, 58);
            gatewayValueLabel.Size = new Size(160, 42);
            gatewayValueLabel.AutoEllipsis = true;

            progressTrack = new Panel();
            progressTrack.BackColor = Color.FromArgb(38, 42, 50);
            progressTrack.Location = new Point(24, 104);
            progressTrack.Size = new Size(328, 7);
            progressTrack.SizeChanged += (sender, args) => ApplyRoundedRegion(progressTrack, ScaleInt(4));
            ApplyRoundedRegion(progressTrack, ScaleInt(4));

            progressFill = new Panel();
            progressFill.BackColor = primaryColor;
            progressFill.Location = new Point(0, 0);
            progressFill.Size = new Size(0, 7);
            progressFill.SizeChanged += (sender, args) => ApplyRoundedRegion(progressFill, ScaleInt(4));
            ApplyRoundedRegion(progressFill, ScaleInt(4));
            progressTrack.Controls.Add(progressFill);

            detailLabel = new Label();
            detailLabel.AutoSize = false;
            detailLabel.Text = "点击测试延迟检查 ChatGPT 访问。";
            detailLabel.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            detailLabel.ForeColor = mutedTextColor;
            detailLabel.Location = new Point(24, 118);
            detailLabel.Size = new Size(328, 22);
            detailLabel.AutoEllipsis = true;

            testButton = new Button();
            testButton.Text = "测试延迟";
            testButton.Location = new Point(24, 146);
            testButton.Size = new Size(328, 36);
            StylePrimaryButton(testButton);
            testButton.Click += TestButton_Click;

            Controls.Add(titleLabel);
            Controls.Add(settingsButton);
            Controls.Add(helperLabel);
            Controls.Add(powerButton);
            Controls.Add(routeStateLabel);
            Controls.Add(cardPanel);
            cardPanel.Controls.Add(cardTitleLabel);
            cardPanel.Controls.Add(connectionBadgeLabel);
            cardPanel.Controls.Add(gatewayCaptionLabel);
            cardPanel.Controls.Add(gatewayValueLabel);
            cardPanel.Controls.Add(progressTrack);
            cardPanel.Controls.Add(detailLabel);
            cardPanel.Controls.Add(testButton);
            testButton.SizeChanged += (sender, args) => ApplyRoundedRegion(testButton, ScaleInt(12));
            cardPanel.ResumeLayout(false);
            ResumeLayout(false);
            ApplyDpiAwareLayout();
            ReapplyControlRegions();

            loadingTimer = new System.Windows.Forms.Timer();
            loadingTimer.Interval = 500;
            loadingTimer.Tick += LoadingTimer_Tick;

            refreshTimer = new System.Windows.Forms.Timer();
            refreshTimer.Interval = 3000;
            refreshTimer.Tick += RefreshTimer_Tick;
            refreshTimer.Start();

            UpdateRouteVisualState();
            Shown += RefreshTimer_Tick;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDpiAwareLayout();
            TryUseDarkTitleBar();
            TrySetAppIcon();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyDpiAwareLayout();
            ReapplyControlRegions();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ReapplyControlRegions();
            if (WindowState == FormWindowState.Minimized)
            {
                Hide();
            }
        }

        private void ApplyDpiAwareLayout()
        {
            dpiScale = GetCurrentDpiScale();
            Size clientSize = ScaleSize(BaseClientWidth, BaseClientHeight);

            SuspendLayout();
            if (cardPanel != null)
            {
                cardPanel.SuspendLayout();
            }

            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            ClientSize = clientSize;
            Size fixedWindowSize = SizeFromClientSize(clientSize);
            MinimumSize = fixedWindowSize;
            MaximumSize = fixedWindowSize;
            Font = UiFont(12F, FontStyle.Regular);

            titleLabel.Font = UiFont(24F, FontStyle.Bold);
            titleLabel.Location = ScalePoint(28, 22);
            titleLabel.Size = ScaleSize(270, 40);

            settingsButton.Location = ScalePoint(370, 24);
            settingsButton.Size = ScaleSize(40, 36);

            helperLabel.Font = UiFont(12F, FontStyle.Bold);
            helperLabel.Location = ScalePoint(30, 60);
            helperLabel.Size = ScaleSize(210, 22);

            powerButton.Location = ScalePoint(130, 122);
            powerButton.Size = ScaleSize(180, 180);

            routeStateLabel.Font = UiFont(15F, FontStyle.Bold);
            routeStateLabel.Location = ScalePoint(40, 318);
            routeStateLabel.Size = ScaleSize(360, 32);

            cardPanel.Location = ScalePoint(30, 382);
            cardPanel.Size = ScaleSize(380, 190);

            cardTitleLabel.Font = UiFont(20F, FontStyle.Bold);
            cardTitleLabel.Location = ScalePoint(22, 18);
            cardTitleLabel.Size = ScaleSize(170, 34);

            connectionBadgeLabel.Font = UiFont(11F, FontStyle.Bold);
            connectionBadgeLabel.Location = ScalePoint(264, 21);
            connectionBadgeLabel.Size = ScaleSize(88, 26);

            gatewayCaptionLabel.Font = UiFont(14F, FontStyle.Bold);
            gatewayCaptionLabel.Location = ScalePoint(24, 66);
            gatewayCaptionLabel.Size = ScaleSize(130, 26);

            gatewayValueLabel.Font = UiFont(28F, FontStyle.Bold);
            gatewayValueLabel.Location = ScalePoint(176, 54);
            gatewayValueLabel.Size = ScaleSize(176, 48);

            progressTrack.Location = ScalePoint(24, 106);
            progressTrack.Size = ScaleSize(BaseProgressWidth, 7);

            detailLabel.Font = UiFont(11F, FontStyle.Regular);
            detailLabel.Location = ScalePoint(24, 121);
            detailLabel.Size = ScaleSize(BaseProgressWidth, 22);

            testButton.Font = UiFont(12F, FontStyle.Bold);
            testButton.Location = ScalePoint(24, 148);
            testButton.Size = ScaleSize(BaseProgressWidth, 36);

            ApplyProgressWidth();

            if (cardPanel != null)
            {
                cardPanel.ResumeLayout(false);
                cardPanel.Invalidate();
            }
            ResumeLayout(false);
            ReapplyControlRegions();
            settingsButton.Invalidate();
            powerButton.Invalidate();
            Invalidate();
        }

        private float GetCurrentDpiScale()
        {
            try
            {
                float dpiRatio;
                using (Graphics graphics = IsHandleCreated ? CreateGraphics() : Graphics.FromHwnd(IntPtr.Zero))
                {
                    dpiRatio = graphics.DpiX / 96F;
                }

                // Use the screen work area to compute a proportion-based scale.
                // The design baseline is 1080p (1920x1080 logical pixels at 96dpi).
                // On screens with higher logical resolution (e.g. 4K at 100%/125% DPI),
                // the window must grow proportionally so it occupies the same
                // percentage of the screen regardless of resolution.
                Rectangle workArea;
                try
                {
                    Screen currentScreen = IsHandleCreated
                        ? Screen.FromHandle(Handle)
                        : Screen.PrimaryScreen;
                    workArea = currentScreen.WorkingArea;
                }
                catch
                {
                    workArea = Screen.PrimaryScreen.WorkingArea;
                }

                // WorkingArea is in physical pixels when PerMonitorV2 is declared.
                // Divide by dpiRatio to get logical pixel dimensions, then compute
                // how the logical screen compares to the 1080p reference.
                float logicalWidth = workArea.Width / dpiRatio;
                float logicalHeight = workArea.Height / dpiRatio;

                float scaleByWidth = logicalWidth / ReferenceScreenWidth;
                float scaleByHeight = logicalHeight / ReferenceScreenHeight;
                float screenRatio = Math.Min(scaleByWidth, scaleByHeight);

                // Final scale = dpiRatio (to get physical pixels) * screenRatio
                // (to maintain screen proportion). Clamp to at least 1.
                return Math.Max(1F, dpiRatio * screenRatio);
            }
            catch
            {
                return 1F;
            }
        }

        private int ScaleInt(int value)
        {
            return (int)Math.Round(value * dpiScale);
        }

        private Point ScalePoint(int x, int y)
        {
            return new Point(ScaleInt(x), ScaleInt(y));
        }

        private Size ScaleSize(int width, int height)
        {
            return new Size(Math.Max(1, ScaleInt(width)), Math.Max(1, ScaleInt(height)));
        }

        private Font UiFont(float pixelSize, FontStyle style, string family = "Microsoft YaHei UI")
        {
            return new Font(family, Math.Max(1F, pixelSize * dpiScale), style, GraphicsUnit.Pixel);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!allowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            if (isProcessing)
            {
                e.Cancel = true;
                exitRequested = true;
                refreshTimer.Stop();
                return;
            }

            isClosing = true;
            refreshTimer.Stop();
            refreshTimer.Dispose();
            loadingTimer.Stop();
            loadingTimer.Dispose();
            trayIcon.Visible = false;
            trayIcon.Dispose();
            trayMenu.Dispose();
            if (inactiveTrayIcon != null)
            {
                inactiveTrayIcon.Dispose();
                inactiveTrayIcon = null;
            }
            if (activeTrayIcon != null)
            {
                activeTrayIcon.Dispose();
                activeTrayIcon = null;
            }
            base.OnFormClosing(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (SolidBrush blueGlow = new SolidBrush(Color.FromArgb(18, primaryColor)))
            using (SolidBrush warmGlow = new SolidBrush(Color.FromArgb(14, 255, 183, 134)))
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillEllipse(blueGlow, ScaleInt(285), -ScaleInt(75), ScaleInt(230), ScaleInt(230));
                e.Graphics.FillEllipse(warmGlow, -ScaleInt(95), ScaleInt(455), ScaleInt(250), ScaleInt(250));
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            if (startMinimized && !hasShownOnce)
            {
                if (!IsHandleCreated)
                {
                    CreateHandle();
                }
                base.SetVisibleCore(false);
                return;
            }

            base.SetVisibleCore(value);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == ShowExistingInstanceMessage)
            {
                RestoreFromTray();
                return;
            }

            base.WndProc(ref m);
        }

        private void LoadingTimer_Tick(object sender, EventArgs e)
        {
            loadingDotCount = (loadingDotCount + 1) % 4;
            routeStateLabel.Text = loadingBaseText + new string('.', loadingDotCount);
        }

        private void StartLoading(string text)
        {
            isProcessing = true;
            powerButton.Enabled = false;
            testButton.Enabled = false;
            settingsButton.Enabled = false;
            loadingBaseText = text;
            loadingDotCount = 0;
            routeStateLabel.Text = text;
            routeStateLabel.ForeColor = primaryColor;
            loadingTimer.Start();
            UpdateTrayState();
        }

        private void StopLoading()
        {
            isProcessing = false;
            powerButton.Enabled = true;
            testButton.Enabled = !isTesting;
            settingsButton.Enabled = !isRefreshing;
            loadingTimer.Stop();
            UpdateTrayState();
        }

        private async void PowerButton_Click(object sender, EventArgs e)
        {
            await ExecutePowerActionAsync();
        }

        internal async Task ExecutePowerActionAsync()
        {
            if (isProcessing || isClosing || exitFlowActive || exitRequested) return;

            autoFailureCount = 0;
            nextAutoAttempt = DateTime.MinValue;
            gatewayHealthFailureCount = 0;
            isWaitingNetworkStabilize = false;
            try
            {
                StartLoading("正在核对网络状态");
                NetworkSnapshot snapshot = await ReadAndApplySnapshotAsync();
                if (isClosing || IsDisposed || exitRequested) return;
                if (!snapshot.HasOriginal && snapshot.IsActive)
                    throw new InvalidOperationException("检测到旁路由配置，但没有可用的原始备份。已停止修改，请先确认网络配置，避免覆盖恢复依据。");
                userManuallyDisabled = snapshot.HasOriginal;
                if (snapshot.HasOriginal && !string.IsNullOrEmpty(snapshot.Ssid))
                {
                    lastSsid = snapshot.Ssid;
                }
                await ChangeGatewayAsync(!snapshot.HasOriginal, snapshot.GatewayIp, false);
            }
            catch (Exception ex)
            {
                ReportOperationError("无法切换网络：" + ex.Message, false);
            }
            finally
            {
                FinishOperation();
            }
        }

        private async Task<NetworkSnapshot> ReadAndApplySnapshotAsync()
        {
            // A manual action can join the in-flight refresh without starting another probe.
            Task<NetworkSnapshot> readTask = snapshotReadTask ??
                (snapshotReadTask = Task.Run(() => gatewayOperations.GetSnapshot()));
            try
            {
                NetworkSnapshot snapshot = await readTask;
                if (snapshot == null) throw new InvalidOperationException("未能读取网络状态，请重试。");
                if (!isClosing && !IsDisposed)
                {
                    latestSnapshot = snapshot;
                    observedNetwork = snapshot.Network;
                    enabledByApp = snapshot.IsActive;
                    hasOriginalConfig = snapshot.HasOriginal;
                    hasRouteDrift = snapshot.HasCompetingDefaultRoute;
                    hasValidNetworkState = true;
                    UpdateRouteVisualState();
                }
                return snapshot;
            }
            catch
            {
                hasValidNetworkState = false;
                if (!isClosing && !IsDisposed) UpdateRouteVisualState();
                throw;
            }
            finally
            {
                if (ReferenceEquals(snapshotReadTask, readTask)) snapshotReadTask = null;
            }
        }

        private async Task<bool> ChangeGatewayAsync(bool enable, string configIp, bool automatic)
        {
            try
            {
                StartLoading(enable ? "正在配置旁路由" : "正在恢复原始网络");
                await Task.Run(() =>
                {
                    if (enable) gatewayOperations.Enable(configIp);
                    else gatewayOperations.Restore(configIp);
                });
                NetworkSnapshot snapshot = await ReadAndApplySnapshotAsync();
                if (enable ? !snapshot.IsActive : snapshot.HasOriginal)
                    throw new InvalidOperationException("操作后的网络状态与预期不一致，请检查当前连接后重试。");
                if (enable) RunLatencyTest();
                return true;
            }
            catch (Exception ex)
            {
                string message = (enable ? "配置旁路由失败：" : "恢复网络配置失败：") + ex.Message;
                try { await ReadAndApplySnapshotAsync(); }
                catch (Exception refreshError) { message += "\n无法确认操作后的状态：" + refreshError.Message; }
                ReportOperationError(message, automatic);
                return false;
            }
        }

        private async Task<bool> RepairTargetGatewayAsync(string configIp, bool automatic)
        {
            try
            {
                StartLoading("正在修复旁路由路由");
                await Task.Run(() => gatewayOperations.RepairTarget(configIp));
                NetworkSnapshot snapshot = await ReadAndApplySnapshotAsync();
                if (!snapshot.IsActive || snapshot.HasCompetingDefaultRoute)
                    throw new InvalidOperationException("操作后的默认路由仍未切换到目标旁路由。");
                return true;
            }
            catch (Exception ex)
            {
                ReportOperationError("修复旁路由路由失败：" + ex.Message, automatic);
                return false;
            }
        }

        private void ReportOperationError(string message, bool automatic)
        {
            if (isClosing || IsDisposed) return;
            if (automatic)
            {
                autoFailureCount++;
                nextAutoAttempt = DateTime.UtcNow.AddSeconds(Math.Min(300, 15 * Math.Pow(2, autoFailureCount - 1)));
                trayIcon.ShowBalloonTip(5000, "旁路由助手", message + (autoFailureCount >= 5 ? " 自动重试已暂停，请手动处理。" : " 稍后重试。"), ToolTipIcon.Warning);
            }
            else
            {
                detailLabel.Text = message;
                showOperationError(message);
            }
        }

        private void FinishOperation()
        {
            if (isClosing || IsDisposed) return;
            StopLoading();
            UpdateRouteVisualState();
            if (exitRequested && !isRefreshing && !exitFlowActive)
            {
                exitRequested = false;
                ExitMenuItem_Click(this, EventArgs.Empty);
            }
        }

        private void TestButton_Click(object sender, EventArgs e)
        {
            RunLatencyTest();
        }

        private async void RunLatencyTest()
        {
            if (isTesting || isClosing || IsDisposed) return;
            isTesting = true;
            testButton.Enabled = false;
            testButton.Text = "测试中...";
            connectionBadgeLabel.Text = "检测中";
            connectionBadgeLabel.ForeColor = primaryColor;
            gatewayValueLabel.Text = "--s";
            detailLabel.Text = "正在连接 chatgpt.com...";
            SetProgress(20, primaryDimColor);

            try
            {
                LatencyResult result = await Task.Run(() => ChatGptLatencyTester.Test());
                if (!isClosing && !IsDisposed) ApplyLatencyResult(result);
            }
            finally
            {
                isTesting = false;
                if (!isClosing && !IsDisposed)
                {
                    testButton.Enabled = !isProcessing;
                    testButton.Text = "测试延迟";
                }
            }
        }

        private void SettingsButton_Click(object sender, EventArgs e)
        {
            if (isProcessing || isRefreshing || isClosing) return;
            refreshTimer.Stop();
            string previousInterface = GatewayManager.GetConfigInterfaceId();
            using (SettingsForm sf = new SettingsForm())
            {
                if (sf.ShowDialog(this) == DialogResult.OK)
                {
                    autoFailureCount = 0;
                    nextAutoAttempt = DateTime.MinValue;
                    pendingSsid = null;
                    if (!string.Equals(previousInterface, GatewayManager.GetConfigInterfaceId(), StringComparison.OrdinalIgnoreCase))
                    {
                        userManuallyDisabled = false;
                        lastSsid = null;
                        lastNetworkKey = null;
                        gatewayHealthFailureCount = 0;
                    }
                }
            }
            if (!isClosing && !IsDisposed)
            {
                refreshTimer.Start();
                RefreshTimer_Tick(this, EventArgs.Empty);
            }
        }

        internal static double GetNetworkDebounceSeconds(NetworkSnapshot snapshot)
        {
            if (snapshot != null && snapshot.Network != null && snapshot.Network.IsConnected &&
                !string.IsNullOrEmpty(snapshot.Network.IPv4Address) &&
                !string.IsNullOrEmpty(snapshot.Network.Gateway))
            {
                return 2.5;
            }
            return 10.0;
        }

        private bool HasPendingAutomaticTransition(NetworkSnapshot snapshot)
        {
            if (snapshot == null || autoFailureCount >= 5 || DateTime.UtcNow < nextAutoAttempt) return false;
            if (hasOriginalConfig && snapshot.NeedsRestore) return true;
            bool willResetManualDisable = !string.IsNullOrEmpty(snapshot.Ssid) && snapshot.Ssid != lastSsid && lastSsid != null;
            bool effectiveManualDisable = userManuallyDisabled && !willResetManualDisable;
            return !enabledByApp && !hasOriginalConfig && snapshot.AutoEnable &&
                snapshot.AutoEnableEligible && !effectiveManualDisable;
        }

        private void SetWaitingNetworkStabilize(bool waiting)
        {
            if (isWaitingNetworkStabilize == waiting) return;
            isWaitingNetworkStabilize = waiting;
            if (!isClosing && !IsDisposed) UpdateRouteVisualState();
        }

        private async void RefreshTimer_Tick(object sender, EventArgs e)
        {
            if (isProcessing || isRefreshing || isClosing || exitRequested) return;
            isRefreshing = true;
            bool automaticOperationStarted = false;
            settingsButton.Enabled = false;
            try
            {
                NetworkSnapshot snapshot = await ReadAndApplySnapshotAsync();
                if (isClosing || IsDisposed) return;
                if (exitRequested) return;
                if (isProcessing) return;

                string currentSsid = snapshot.Ssid;
                DateTime observedAt = DateTime.UtcNow;
                if (observedAt < lastObservationAt || (observedAt - lastObservationAt).TotalSeconds > 15)
                {
                    pendingSsid = null;
                    gatewayHealthFailureCount = 0;
                }
                lastObservationAt = observedAt;
                if (!snapshot.NetworkStateKnown)
                {
                    pendingSsid = null;
                    gatewayHealthFailureCount = 0;
                    SetWaitingNetworkStabilize(false);
                    return;
                }
                string networkKey = snapshot.NetworkKey;
                if (networkKey != pendingSsid)
                {
                    pendingSsid = networkKey;
                    pendingSsidSince = DateTime.UtcNow;
                    gatewayHealthFailureCount = 0;
                    SetWaitingNetworkStabilize(HasPendingAutomaticTransition(snapshot));
                    return;
                }
                double debounceSeconds = GetNetworkDebounceSeconds(snapshot);
                if ((DateTime.UtcNow - pendingSsidSince).TotalSeconds < debounceSeconds)
                {
                    SetWaitingNetworkStabilize(HasPendingAutomaticTransition(snapshot));
                    return;
                }
                SetWaitingNetworkStabilize(false);
                if (!string.IsNullOrEmpty(currentSsid) && currentSsid != lastSsid)
                {
                    if (lastSsid != null) userManuallyDisabled = false;
                    lastSsid = currentSsid;
                }
                if (networkKey != lastNetworkKey)
                {
                    lastNetworkKey = networkKey;
                    autoFailureCount = 0;
                    nextAutoAttempt = DateTime.MinValue;
                    nextHealthCheck = DateTime.MinValue;
                    gatewayHealthFailureCount = 0;
                }
                if (autoFailureCount >= 5 || DateTime.UtcNow < nextAutoAttempt) return;

                bool success = false;
                string notification = null;
                if (hasOriginalConfig && snapshot.NeedsRestore)
                {
                    automaticOperationStarted = true;
                    success = await ChangeGatewayAsync(false, snapshot.GatewayIp, true);
                    notification = "原网络已断开或变化，已清理原网卡的旁路由配置。";
                    NetworkSnapshot postRestore = latestSnapshot;
                    if (success && !isClosing && !IsDisposed && postRestore != null &&
                        postRestore.NetworkStateKnown && !hasOriginalConfig && !enabledByApp &&
                        postRestore.AutoEnable && postRestore.AutoEnableEligible && !userManuallyDisabled)
                    {
                        bool enabledOnNewNetwork = await ChangeGatewayAsync(true, postRestore.GatewayIp, true);
                        if (enabledOnNewNetwork)
                        {
                            gatewayHealthFailureCount = 0;
                            nextHealthCheck = DateTime.UtcNow.AddSeconds(30);
                            string networkName = !string.IsNullOrEmpty(postRestore.Ssid)
                                ? postRestore.Ssid
                                : (postRestore.Network != null && !string.IsNullOrEmpty(postRestore.Network.InterfaceAlias)
                                    ? postRestore.Network.InterfaceAlias
                                    : "目标网络");
                            notification = "已切换到 " + networkName + " 并自动启用旁路由。";
                        }
                        else
                        {
                            success = false;
                            notification = null;
                        }
                    }
                }
                else if (hasOriginalConfig && snapshot.CanMaintain)
                {
                    if (snapshot.HasCompetingDefaultRoute)
                    {
                        automaticOperationStarted = true;
                        success = await RepairTargetGatewayAsync(snapshot.GatewayIp, true);
                        if (!success) return;
                        detailLabel.Text = "已修复重新出现的默认路由，原始备份保持不变。";
                    }
                    else if (!snapshot.IsActive)
                    {
                        automaticOperationStarted = true;
                        userManuallyDisabled = true;
                        success = await ChangeGatewayAsync(false, snapshot.GatewayIp, true);
                        notification = "旁路由配置发生变化，已恢复原始网络；自动启用已暂停。";
                    }

                    if (hasOriginalConfig && enabledByApp && DateTime.UtcNow >= nextHealthCheck)
                    {
                        automaticOperationStarted = true;
                        StartLoading("正在检查旁路由连通性");
                        try
                        {
                            bool healthy = await Task.Run(() => gatewayOperations.CheckHealth(snapshot.GatewayIp));
                            gatewayHealthFailureCount = healthy ? 0 : gatewayHealthFailureCount + 1;
                            nextHealthCheck = DateTime.UtcNow.AddSeconds(30);
                        }
                        catch
                        {
                            gatewayHealthFailureCount = 0;
                            nextHealthCheck = DateTime.UtcNow.AddSeconds(30);
                            throw;
                        }
                        if (gatewayHealthFailureCount >= 3)
                        {
                            userManuallyDisabled = true;
                            success = await ChangeGatewayAsync(false, snapshot.GatewayIp, true);
                            notification = "旁路由连续三轮连通性检查失败，已恢复原网络；请检查旁路由后手动启用。";
                        }
                    }
                }
                else if (!enabledByApp && !hasOriginalConfig && snapshot.AutoEnable &&
                    snapshot.AutoEnableEligible && !userManuallyDisabled)
                {
                    automaticOperationStarted = true;
                    success = await ChangeGatewayAsync(true, snapshot.GatewayIp, true);
                    gatewayHealthFailureCount = 0;
                    nextHealthCheck = DateTime.UtcNow.AddSeconds(30);
                    string networkName = !string.IsNullOrEmpty(snapshot.Ssid)
                        ? snapshot.Ssid
                        : (snapshot.Network != null && !string.IsNullOrEmpty(snapshot.Network.InterfaceAlias)
                            ? snapshot.Network.InterfaceAlias
                            : "目标网络");
                    notification = "已连接到 " + networkName + "，自动启用旁路由。";
                }
                if (success && !isClosing && !IsDisposed)
                {
                    autoFailureCount = 0;
                    if (notification != null) trayIcon.ShowBalloonTip(5000, "旁路由助手", notification, ToolTipIcon.Info);
                }
            }
            catch (Exception ex)
            {
                pendingSsid = null;
                if (!isClosing && !IsDisposed) detailLabel.Text = "状态检查失败：" + ex.Message;
            }
            finally
            {
                if (automaticOperationStarted) FinishOperation();
                isRefreshing = false;
                if (!isClosing && !IsDisposed)
                {
                    powerButton.Enabled = !isProcessing;
                    settingsButton.Enabled = !isProcessing;
                    if (exitRequested)
                    {
                        exitRequested = false;
                        ExitMenuItem_Click(this, EventArgs.Empty);
                    }
                }
            }
        }

        private void UpdateRouteVisualState()
        {
            if (isProcessing) return;
            WifiConfig current = observedNetwork;
            string alias = current == null ? "未检测到活动连接" : current.InterfaceAlias;

            if (hasValidNetworkState && hasRouteDrift)
            {
                powerButton.BackColor = Color.FromArgb(50, 53, 60);
                powerButton.ForeColor = warningColor;
                routeStateLabel.Text = autoFailureCount >= 5 ? "默认路由仍有冲突（请手动恢复）" : "默认路由发生变化（等待修复）";
                routeStateLabel.ForeColor = warningColor;
            }
            else if (hasValidNetworkState && enabledByApp)
            {
                powerButton.BackColor = primaryColor;
                powerButton.ForeColor = Color.FromArgb(0, 46, 106);
                routeStateLabel.Text = alias + " 已切到旁路由";
                routeStateLabel.ForeColor = primaryColor;
            }
            else if (hasValidNetworkState && isWaitingNetworkStabilize)
            {
                powerButton.BackColor = Color.FromArgb(50, 53, 60);
                powerButton.ForeColor = primaryColor;
                routeStateLabel.Text = hasOriginalConfig
                    ? alias + " 检测到网络切换，等待稳定后自动处理…"
                    : alias + " 检测到已记住网络，等待稳定后自动启用…";
                routeStateLabel.ForeColor = primaryColor;
            }
            else
            {
                powerButton.BackColor = Color.FromArgb(50, 53, 60);
                powerButton.ForeColor = Color.FromArgb(194, 198, 214);
                routeStateLabel.Text = !hasValidNetworkState ? "网络状态待确认（点击电源重新检查）" :
                    (hasOriginalConfig ? alias + " 配置待恢复（点击电源恢复）" : alias + " 未启用旁路由");
                routeStateLabel.ForeColor = mutedTextColor;
            }
            UpdateTrayState();
        }

        private void UpdateTrayState()
        {
            if (trayIcon == null || isClosing || IsDisposed) return;

            bool isActive = hasValidNetworkState && enabledByApp && !hasRouteDrift;
            Icon desiredIcon = isActive ? (activeTrayIcon ?? Icon) : (inactiveTrayIcon ?? activeTrayIcon ?? Icon);
            if (desiredIcon != null && (!trayIconShowsActive.HasValue || trayIconShowsActive.Value != isActive || !ReferenceEquals(trayIcon.Icon, desiredIcon)))
            {
                trayIcon.Icon = desiredIcon;
                trayIconShowsActive = isActive;
            }

            string tip;
            if (isProcessing)
            {
                tip = "元信旁路由 - 正在切换中...";
            }
            else if (hasValidNetworkState && hasRouteDrift)
            {
                tip = "元信旁路由 - 默认路由冲突";
            }
            else if (isActive)
            {
                tip = "元信旁路由 - 已启用";
            }
            else if (hasValidNetworkState && isWaitingNetworkStabilize)
            {
                tip = "元信旁路由 - 等待网络稳定...";
            }
            else if (hasValidNetworkState && hasOriginalConfig)
            {
                tip = "元信旁路由 - 配置待恢复";
            }
            else
            {
                tip = "元信旁路由 - 未启用";
            }
            if (trayIcon.Text != tip)
            {
                trayIcon.Text = tip;
            }

            if (trayToggleMenuItem != null)
            {
                trayToggleMenuItem.Enabled = !isProcessing && !isClosing && !exitFlowActive && !exitRequested;
                trayToggleMenuItem.Text = isProcessing
                    ? "正在切换中..."
                    : (hasOriginalConfig ? "关闭旁路由（恢复原网络）" : "启用旁路由");
            }
        }

        private void ApplyLatencyResult(LatencyResult result)
        {
            if (result.Success)
            {
                double seconds = result.ElapsedMilliseconds / 1000.0;
                if (seconds < 1.0)
                {
                    gatewayValueLabel.Text = seconds.ToString("0.00") + "s";
                    connectionBadgeLabel.Text = "连接稳定";
                    connectionBadgeLabel.ForeColor = successColor;
                    detailLabel.Text = "ChatGPT 可达。";
                    SetProgress(300, successColor);
                }
                else if (seconds <= 3.0)
                {
                    gatewayValueLabel.Text = seconds.ToString("0.00") + "s";
                    connectionBadgeLabel.Text = "连接较慢";
                    connectionBadgeLabel.ForeColor = warningColor;
                    detailLabel.Text = "ChatGPT 可达，但响应偏慢。";
                    SetProgress(180, warningColor);
                }
                else
                {
                    gatewayValueLabel.Text = "--s";
                    connectionBadgeLabel.Text = "已超时";
                    connectionBadgeLabel.ForeColor = dangerColor;
                    detailLabel.Text = "超时中止测试。";
                    SetProgress(42, dangerColor);
                }
            }
            else
            {
                gatewayValueLabel.Text = "--s";
                connectionBadgeLabel.Text = result.TimedOut ? "已超时" : "连接失败";
                connectionBadgeLabel.ForeColor = dangerColor;
                detailLabel.Text = result.TimedOut ? "超时中止测试。" : result.ErrorMessage;
                SetProgress(42, dangerColor);
            }
        }

        private void SetProgress(int width, Color color)
        {
            if (width < 0)
            {
                width = 0;
            }
            if (width > BaseProgressWidth)
            {
                width = BaseProgressWidth;
            }

            progressDesignWidth = width;
            progressFill.BackColor = color;
            ApplyProgressWidth();
        }

        private void ApplyProgressWidth()
        {
            if (progressTrack == null || progressFill == null)
            {
                return;
            }

            int width = (int)Math.Round(progressTrack.Width * (progressDesignWidth / (double)BaseProgressWidth));
            if (width < 0)
            {
                width = 0;
            }
            if (width > progressTrack.Width)
            {
                width = progressTrack.Width;
            }

            progressFill.Location = Point.Empty;
            progressFill.Size = new Size(width, progressTrack.Height);
            ApplyRoundedRegion(progressFill, ScaleInt(4));
        }

        private void ReapplyControlRegions()
        {
            if (powerButton != null)
            {
                ApplyCircleRegion(powerButton);
            }
            if (cardPanel != null)
            {
                ApplyRoundedRegion(cardPanel, ScaleInt(22));
            }
            if (connectionBadgeLabel != null)
            {
                ApplyRoundedRegion(connectionBadgeLabel, ScaleInt(12));
            }
            if (progressTrack != null)
            {
                ApplyRoundedRegion(progressTrack, ScaleInt(4));
            }
            if (progressFill != null)
            {
                ApplyRoundedRegion(progressFill, ScaleInt(4));
            }
            if (testButton != null)
            {
                ApplyRoundedRegion(testButton, ScaleInt(12));
            }
        }

        private void StylePrimaryButton(Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = primaryColor;
            button.ForeColor = Color.FromArgb(0, 46, 106);
            button.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            button.UseVisualStyleBackColor = false;
            button.Cursor = Cursors.Hand;
            ApplyRoundedRegion(button, ScaleInt(12));
        }

        private void CardPanel_Paint(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen border = new Pen(cardBorderColor))
            using (GraphicsPath path = RoundedPath(new Rectangle(0, 0, cardPanel.Width - 1, cardPanel.Height - 1), ScaleInt(22)))
            {
                e.Graphics.DrawPath(border, path);
            }
        }

        private void PowerButton_Paint(object sender, PaintEventArgs e)
        {
            Color iconColor = Color.FromArgb(powerButton.Enabled ? 255 : 145, powerButton.ForeColor);
            DrawPowerButtonIcon(e.Graphics, powerButton.ClientRectangle, iconColor);
        }

        private void SettingsButton_Paint(object sender, PaintEventArgs e)
        {
            Color iconColor = Color.FromArgb(settingsButton.Enabled ? 255 : 120, settingsButton.ForeColor);
            DrawSettingsGearIcon(e.Graphics, settingsButton.ClientRectangle, iconColor);
        }

        internal static void DrawPowerButtonIcon(Graphics g, Rectangle bounds, Color color)
        {
            if (g == null || bounds.Width <= 4 || bounds.Height <= 4) return;
            SmoothingMode prevSmoothing = g.SmoothingMode;
            PixelOffsetMode prevOffset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            try
            {
                float d = Math.Min(bounds.Width, bounds.Height);
                float cx = bounds.X + bounds.Width / 2f;
                float cy = bounds.Y + bounds.Height / 2f + d * 0.015f;
                float radius = d * 0.215f;
                float stroke = Math.Max(2f, d * 0.042f);

                using (Pen pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawArc(pen, cx - radius, cy - radius, radius * 2f, radius * 2f, -48f, 276f);
                    g.DrawLine(pen, cx, cy - radius * 1.18f, cx, cy - radius * 0.05f);
                }
            }
            finally
            {
                g.SmoothingMode = prevSmoothing;
                g.PixelOffsetMode = prevOffset;
            }
        }

        internal static void DrawSettingsGearIcon(Graphics g, Rectangle bounds, Color color)
        {
            if (g == null || bounds.Width <= 4 || bounds.Height <= 4) return;
            SmoothingMode prevSmoothing = g.SmoothingMode;
            PixelOffsetMode prevOffset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            try
            {
                float s = Math.Min(bounds.Width, bounds.Height);
                float cx = bounds.X + bounds.Width / 2f;
                float cy = bounds.Y + bounds.Height / 2f;
                float rMid = s * 0.185f;
                float ringStroke = Math.Max(1.8f, s * 0.082f);
                float toothStart = rMid + ringStroke * 0.25f;
                float rOuter = s * 0.305f;
                float toothStroke = Math.Max(1.8f, s * 0.088f);

                using (Pen ringPen = new Pen(color, ringStroke))
                using (Pen toothPen = new Pen(color, toothStroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawEllipse(ringPen, cx - rMid, cy - rMid, rMid * 2f, rMid * 2f);
                    for (int i = 0; i < 8; i++)
                    {
                        double angle = i * Math.PI / 4.0;
                        float cos = (float)Math.Cos(angle);
                        float sin = (float)Math.Sin(angle);
                        g.DrawLine(toothPen,
                            cx + cos * toothStart, cy + sin * toothStart,
                            cx + cos * rOuter, cy + sin * rOuter);
                    }
                }
            }
            finally
            {
                g.SmoothingMode = prevSmoothing;
                g.PixelOffsetMode = prevOffset;
            }
        }

        internal static Icon CreateGrayscaleIcon(Icon source)
        {
            if (source == null) return null;
            using (Bitmap src = source.ToBitmap())
            using (Bitmap gray = new Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(gray))
            using (System.Drawing.Imaging.ImageAttributes attrs = new System.Drawing.Imaging.ImageAttributes())
            {
                System.Drawing.Imaging.ColorMatrix matrix = new System.Drawing.Imaging.ColorMatrix(new[]
                {
                    new float[] { 0.30f, 0.30f, 0.30f, 0f, 0f },
                    new float[] { 0.59f, 0.59f, 0.59f, 0f, 0f },
                    new float[] { 0.11f, 0.11f, 0.11f, 0f, 0f },
                    new float[] { 0f,    0f,    0f,    0.85f, 0f },
                    new float[] { 0f,    0f,    0f,    0f,    1f }
                });
                attrs.SetColorMatrix(matrix);
                g.DrawImage(src, new Rectangle(0, 0, gray.Width, gray.Height),
                    0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);

                IntPtr hIcon = gray.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private void TrySetAppIcon()
        {
            try
            {
                if (activeTrayIcon == null)
                {
                    Icon embeddedIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    if (embeddedIcon != null)
                    {
                        activeTrayIcon = embeddedIcon;
                        inactiveTrayIcon = CreateGrayscaleIcon(embeddedIcon);
                    }
                }

                if (activeTrayIcon != null)
                {
                    Icon = activeTrayIcon;
                    if (IsHandleCreated)
                    {
                        SendMessage(Handle, WM_SETICON, IconSmall, activeTrayIcon.Handle);
                        SendMessage(Handle, WM_SETICON, IconBig, activeTrayIcon.Handle);
                    }
                    UpdateTrayState();
                }
            }
            catch
            {
            }
        }

        private void HideToTray(bool showTip)
        {
            Hide();
        }

        private void RestoreFromTray()
        {
            hasShownOnce = true;
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }

            BringToFront();
            Activate();
        }

        public static void SignalExistingInstance()
        {
            PostMessage(HwndBroadcast, ShowExistingInstanceMessage, IntPtr.Zero, IntPtr.Zero);
        }

        private async void TrayToggleMenuItem_Click(object sender, EventArgs e)
        {
            await ExecutePowerActionAsync();
        }

        private void TrayIcon_DoubleClick(object sender, EventArgs e)
        {
            RestoreFromTray();
        }

        private void ShowMainWindowMenuItem_Click(object sender, EventArgs e)
        {
            RestoreFromTray();
        }

        private async void ExitMenuItem_Click(object sender, EventArgs e)
        {
            if (isClosing || exitFlowActive) return;
            if (isProcessing || isRefreshing)
            {
                exitRequested = true;
                refreshTimer.Stop();
                return;
            }
            exitFlowActive = true;
            refreshTimer.Stop();
            try
            {
                StartLoading("正在核对退出状态");
                NetworkSnapshot snapshot = await ReadAndApplySnapshotAsync();
                StopLoading();
                if (snapshot.HasOriginal || snapshot.IsActive)
                {
                    DialogResult choice = MessageBox.Show(this, "退出前恢复原始网络吗？\n是：恢复后退出。\n否：保留当前配置并退出，网络不会自动恢复。", "退出旁路由助手", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (choice == DialogResult.Cancel) return;
                    if (choice == DialogResult.Yes)
                    {
                        if (!snapshot.HasOriginal) throw new InvalidOperationException("没有可用的原始备份，不能自动恢复。请确认网络配置后选择保留配置退出。");
                        if (!await ChangeGatewayAsync(false, snapshot.GatewayIp, false)) return;
                    }
                }
                StopLoading();
                allowExit = true;
                Close();
            }
            catch (Exception ex)
            {
                ReportOperationError("无法安全退出：" + ex.Message, false);
            }
            finally
            {
                if (!isClosing && !IsDisposed && isProcessing) FinishOperation();
                exitFlowActive = false;
                if (!isClosing && !IsDisposed) refreshTimer.Start();
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private void TryUseDarkTitleBar()
        {
            try
            {
                int useDark = 1;
                DwmSetWindowAttribute(Handle, 20, ref useDark, Marshal.SizeOf(typeof(int)));
                DwmSetWindowAttribute(Handle, 19, ref useDark, Marshal.SizeOf(typeof(int)));
            }
            catch
            {
            }
        }

        private static void ApplyCircleRegion(Control control)
        {
            if (control.Width <= 0 || control.Height <= 0)
            {
                control.Region = null;
                return;
            }

            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(0, 0, control.Width, control.Height);
                control.Region = new Region(path);
            }
        }

        private static void ApplyRoundedRegion(Control control, int radius)
        {
            if (control.Width <= 0 || control.Height <= 0)
            {
                control.Region = null;
                return;
            }

            int safeRadius = Math.Min(radius, Math.Min(control.Width, control.Height) / 2);
            if (safeRadius <= 0)
            {
                control.Region = null;
                return;
            }

            using (GraphicsPath path = RoundedPath(new Rectangle(0, 0, control.Width, control.Height), safeRadius))
            {
                control.Region = new Region(path);
            }
        }

        private static GraphicsPath RoundedPath(Rectangle bounds, int radius)
        {
            int safeRadius = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2);
            int diameter = radius * 2;
            GraphicsPath path = new GraphicsPath();
            if (safeRadius <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }

            diameter = safeRadius * 2;
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class WifiConfig
    {
        public string InterfaceAlias;
        public string InterfaceId;
        public int InterfaceIndex;
        public string IPv4Address;
        public string NetworkAddress;
        public string Gateway;
        public string GatewayIpv6;
        public List<string> Ipv6Gateways = new List<string>();
        public List<string> DnsServers = new List<string>();
        public bool IsDnsDhcp;
        public bool IsIpv6DnsDhcp;
        public bool IsWifi;
        public bool SupportsIpv6;
        public string Ssid;
        public bool IsConnected;
    }

    [DataContract]
    internal sealed class RememberedNetworkProfile
    {
        [DataMember(Order = 1)]
        public string Ssid;

        [DataMember(Order = 2)]
        public string InterfaceId;

        [DataMember(Order = 3)]
        public string InterfaceAlias;

        [DataMember(Order = 4)]
        public bool IsWifi;

        [DataMember(Order = 5)]
        public string GatewayIp;

        [DataMember(Order = 6)]
        public string GatewayIpv6;

        [DataMember(Order = 7)]
        public bool AutoEnable = true;

        public RememberedNetworkProfile Clone()
        {
            return new RememberedNetworkProfile
            {
                Ssid = Ssid ?? string.Empty,
                InterfaceId = InterfaceId ?? string.Empty,
                InterfaceAlias = InterfaceAlias ?? string.Empty,
                IsWifi = IsWifi,
                GatewayIp = GatewayIp ?? string.Empty,
                GatewayIpv6 = GatewayIpv6 ?? string.Empty,
                AutoEnable = AutoEnable
            };
        }

        public override string ToString()
        {
            string networkLabel = IsWifi
                ? (string.IsNullOrEmpty(Ssid) ? "无线网络" : "Wi-Fi: " + Ssid)
                : ("有线: " + (!string.IsNullOrEmpty(InterfaceAlias) ? InterfaceAlias : InterfaceId));
            string targetLabel = string.IsNullOrEmpty(GatewayIpv6)
                ? GatewayIp
                : GatewayIp + " + IPv6";
            return networkLabel + "  →  " + targetLabel + (AutoEnable ? string.Empty : " [手动]");
        }
    }

    internal sealed class NetworkSnapshot
    {
        public WifiConfig Network;
        public string GatewayIp;
        public string GatewayIpv6;
        public string Ssid;
        public string ConfigSsid;
        public RememberedNetworkProfile MatchedProfile;
        public bool AutoEnable;
        public bool AutoEnableEligible;
        public bool IsActive;
        public bool HasOriginal;
        public bool HasCompetingDefaultRoute;
        public bool NetworkStateKnown;
        public string NetworkKey;
        public bool NeedsRestore;
        public bool CanMaintain;
    }

    internal interface IGatewayOperations
    {
        NetworkSnapshot GetSnapshot();
        void Enable(string targetGateway);
        void Restore(string targetGateway);
        void RepairTarget(string targetGateway);
        bool CheckHealth(string targetGateway);
    }

    internal sealed class SystemGatewayOperations : IGatewayOperations
    {
        public NetworkSnapshot GetSnapshot()
        {
            return GatewayManager.GetSnapshot();
        }

        public void Enable(string targetGateway)
        {
            GatewayManager.Enable(targetGateway);
        }

        public void Restore(string targetGateway)
        {
            GatewayManager.Restore(targetGateway);
        }

        public void RepairTarget(string targetGateway)
        {
            GatewayManager.RepairTarget(targetGateway);
        }

        public bool CheckHealth(string targetGateway)
        {
            return GatewayManager.CheckHealth(targetGateway);
        }
    }

    internal sealed class AdapterChoice
    {
        public string Id;
        public string Name;
        public bool IsWifi;
        public bool IsAvailable;
        public bool IsConnected;

        public override string ToString()
        {
            if (string.IsNullOrEmpty(Id)) return "自动选择（兼容旧设置）";
            return Name + " · " + (IsAvailable ? (IsWifi ? "无线" : "有线") +
                (IsConnected ? " / 已连接" : " / 未连接") : "未找到网卡");
        }
    }

    internal sealed class SettingsForm : Form
    {
        private const int BaseWindowWidth = 420;
        private const int BaseWindowHeight = 640;
        private const int ReferenceScreenWidth = 1920;
        private const int ReferenceScreenHeight = 1080;

        private readonly Color backgroundColor = Color.FromArgb(16, 19, 26);
        private readonly Color cardColor = Color.FromArgb(29, 32, 39);
        private readonly Color cardBorderColor = Color.FromArgb(66, 71, 84);
        private readonly Color primaryColor = Color.FromArgb(173, 198, 255);
        private readonly Color textColor = Color.FromArgb(225, 226, 236);
        private readonly Color mutedTextColor = Color.FromArgb(194, 198, 214);

        private readonly Label lblIp;
        private readonly Label lblAdapter;
        private readonly Label adapterHint;
        private readonly ComboBox adapterSelector;
        private readonly Button refreshAdaptersButton;
        private bool loadingAdapters;
        private readonly TextBox txtIp;
        private readonly Label lblIpv6;
        private readonly TextBox txtIpv6;
        private readonly Label lblSsid;
        private readonly TextBox txtSsid;
        private readonly Button btnGetSsid;
        private readonly Label lblProfiles;
        private readonly ListBox profileListBox;
        private readonly Button btnRememberProfile;
        private readonly Button btnToggleProfileAuto;
        private readonly Button btnDeleteProfile;
        private readonly List<RememberedNetworkProfile> rememberedProfiles;
        private readonly CheckBox chkAutoEnable;
        private readonly CheckBox chkAutoStart;
        private readonly Button btnSave;
        private readonly Button btnCancel;
        private float dpiScale = 1F;

        public SettingsForm()
        {
            Text = "设置";
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(BaseWindowWidth, BaseWindowHeight);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = backgroundColor;
            ForeColor = textColor;
            Font = new Font("Microsoft YaHei UI", 9F);
            SuspendLayout();

            rememberedProfiles = new List<RememberedNetworkProfile>();
            foreach (RememberedNetworkProfile profile in GatewayManager.GetRememberedProfiles())
            {
                if (profile != null) rememberedProfiles.Add(profile.Clone());
            }

            lblAdapter = new Label { Text = "目标网卡：", ForeColor = mutedTextColor };
            adapterSelector = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = cardColor, ForeColor = textColor, FlatStyle = FlatStyle.Flat, DropDownWidth = 600 };
            adapterSelector.Items.Add(new AdapterChoice { Id = "" });
            string savedInterface = GatewayManager.GetConfigInterfaceId();
            if (!string.IsNullOrEmpty(savedInterface))
                adapterSelector.Items.Add(new AdapterChoice { Id = savedInterface, Name = savedInterface });
            adapterSelector.SelectedIndex = adapterSelector.Items.Count - 1;
            refreshAdaptersButton = new Button { Text = "刷新", FlatStyle = FlatStyle.Flat,
                BackColor = cardColor, ForeColor = primaryColor };
            refreshAdaptersButton.FlatAppearance.BorderColor = cardBorderColor;
            refreshAdaptersButton.Click += async (sender, args) => await LoadAdaptersAsync();
            adapterHint = new Label { Text = "切换网卡前，请先恢复已接管的网络。", ForeColor = mutedTextColor };

            lblIp = new Label { Text = "旁路由 IP 地址:", Location = new Point(25, 20), Size = new Size(200, 20), ForeColor = mutedTextColor };
            txtIp = new TextBox { Text = GatewayManager.GetConfigGatewayIp(), Location = new Point(25, 42), Size = new Size(355, 25), BackColor = cardColor, ForeColor = textColor, BorderStyle = BorderStyle.FixedSingle };

            lblIpv6 = new Label { Text = "旁路由 IPv6 地址 (可选):", Location = new Point(25, 80), Size = new Size(200, 20), ForeColor = mutedTextColor };
            txtIpv6 = new TextBox { Text = GatewayManager.GetConfigGatewayIpv6(), Location = new Point(25, 102), Size = new Size(355, 25), BackColor = cardColor, ForeColor = textColor, BorderStyle = BorderStyle.FixedSingle };

            lblSsid = new Label { Text = "Wi-Fi SSID（有线网卡留空）:", Location = new Point(25, 142), Size = new Size(280, 20), ForeColor = mutedTextColor };
            txtSsid = new TextBox { Text = GatewayManager.GetConfigSsid(), Location = new Point(25, 164), Size = new Size(255, 25), BackColor = cardColor, ForeColor = textColor, BorderStyle = BorderStyle.FixedSingle };
            
            btnGetSsid = new Button { Text = "获取当前", Location = new Point(290, 163), Size = new Size(90, 26), FlatStyle = FlatStyle.Flat, BackColor = cardColor, ForeColor = primaryColor };
            btnGetSsid.FlatAppearance.BorderColor = cardBorderColor;
            btnGetSsid.Click += BtnGetSsid_Click;

            lblProfiles = new Label { Text = "已记住的网络（单 SSID 独立配置，启用成功自动记住）:", ForeColor = mutedTextColor };
            profileListBox = new ListBox
            {
                BackColor = cardColor,
                ForeColor = textColor,
                BorderStyle = BorderStyle.FixedSingle,
                IntegralHeight = false
            };
            profileListBox.SelectedIndexChanged += ProfileListBox_SelectedIndexChanged;

            btnRememberProfile = new Button { Text = "记住/更新", FlatStyle = FlatStyle.Flat, BackColor = cardColor, ForeColor = primaryColor };
            btnRememberProfile.FlatAppearance.BorderColor = cardBorderColor;
            btnRememberProfile.Click += BtnRememberProfile_Click;

            btnToggleProfileAuto = new Button { Text = "切换自动启用", FlatStyle = FlatStyle.Flat, BackColor = cardColor, ForeColor = textColor };
            btnToggleProfileAuto.FlatAppearance.BorderColor = cardBorderColor;
            btnToggleProfileAuto.Click += BtnToggleProfileAuto_Click;

            btnDeleteProfile = new Button { Text = "删除选中", FlatStyle = FlatStyle.Flat, BackColor = cardColor, ForeColor = mutedTextColor };
            btnDeleteProfile.FlatAppearance.BorderColor = cardBorderColor;
            btnDeleteProfile.Click += BtnDeleteProfile_Click;

            chkAutoEnable = new CheckBox { Text = "连接已记住的网络时自动启用旁路由", Checked = GatewayManager.GetConfigAutoEnable(), Location = new Point(25, 205), Size = new Size(355, 25), ForeColor = textColor };

            chkAutoStart = new CheckBox { Text = "开机自启动 (以最高权限静默启动)", Checked = GatewayManager.GetConfigAutoStart(), Location = new Point(25, 238), Size = new Size(355, 25), ForeColor = textColor };

            btnSave = new Button { Text = "保存", Location = new Point(190, 542), Size = new Size(90, 35), FlatStyle = FlatStyle.Flat, BackColor = primaryColor, ForeColor = Color.FromArgb(0, 46, 106) };
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            btnSave.Click += BtnSave_Click;

            btnCancel = new Button { Text = "取消", Location = new Point(290, 542), Size = new Size(90, 35), FlatStyle = FlatStyle.Flat, BackColor = cardColor, ForeColor = mutedTextColor };
            btnCancel.FlatAppearance.BorderColor = cardBorderColor;
            btnCancel.Click += (s, e) => Close();

            Controls.Add(lblIp);
            Controls.Add(lblAdapter);
            Controls.Add(adapterSelector);
            Controls.Add(refreshAdaptersButton);
            Controls.Add(adapterHint);
            Controls.Add(txtIp);
            Controls.Add(lblIpv6);
            Controls.Add(txtIpv6);
            Controls.Add(lblSsid);
            Controls.Add(txtSsid);
            Controls.Add(btnGetSsid);
            Controls.Add(lblProfiles);
            Controls.Add(profileListBox);
            Controls.Add(btnRememberProfile);
            Controls.Add(btnToggleProfileAuto);
            Controls.Add(btnDeleteProfile);
            Controls.Add(chkAutoEnable);
            Controls.Add(chkAutoStart);
            Controls.Add(btnSave);
            Controls.Add(btnCancel);
            adapterSelector.SelectedIndexChanged += (sender, args) => UpdateAdapterControls();
            Shown += async (sender, args) => await LoadAdaptersAsync();
            RefreshProfileList(-1);
            UpdateAdapterControls();
            ResumeLayout(false);
            ApplyDpiAwareLayout();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDpiAwareLayout();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyDpiAwareLayout();
        }

        private void ApplyDpiAwareLayout()
        {
            dpiScale = GetCurrentDpiScale();
            Size scaledWindowSize = ScaleSize(BaseWindowWidth, BaseWindowHeight);

            SuspendLayout();
            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            Size = scaledWindowSize;
            MinimumSize = scaledWindowSize;
            MaximumSize = scaledWindowSize;
            Font = UiFont(12F, FontStyle.Regular);

            lblAdapter.Font = UiFont(12F, FontStyle.Regular);
            lblAdapter.Location = ScalePoint(25, 14);
            lblAdapter.Size = ScaleSize(355, 22);
            adapterSelector.Font = UiFont(12F, FontStyle.Regular);
            adapterSelector.Location = ScalePoint(25, 38);
            adapterSelector.Size = ScaleSize(255, 28);
            adapterSelector.DropDownWidth = ScaleInt(600);
            refreshAdaptersButton.Font = UiFont(12F, FontStyle.Regular);
            refreshAdaptersButton.Location = ScalePoint(290, 37);
            refreshAdaptersButton.Size = ScaleSize(90, 28);
            adapterHint.Font = UiFont(11F, FontStyle.Regular);
            adapterHint.Location = ScalePoint(25, 70);
            adapterHint.Size = ScaleSize(355, 24);

            lblIp.Font = UiFont(12F, FontStyle.Regular);
            lblIp.Location = ScalePoint(25, 102);
            lblIp.Size = ScaleSize(355, 22);

            txtIp.Font = UiFont(12F, FontStyle.Regular);
            txtIp.Location = ScalePoint(25, 124);
            txtIp.Size = ScaleSize(355, 26);

            lblIpv6.Font = UiFont(12F, FontStyle.Regular);
            lblIpv6.Location = ScalePoint(25, 160);
            lblIpv6.Size = ScaleSize(355, 22);

            txtIpv6.Font = UiFont(12F, FontStyle.Regular);
            txtIpv6.Location = ScalePoint(25, 182);
            txtIpv6.Size = ScaleSize(355, 26);

            lblSsid.Font = UiFont(12F, FontStyle.Regular);
            lblSsid.Location = ScalePoint(25, 218);
            lblSsid.Size = ScaleSize(355, 22);

            txtSsid.Font = UiFont(12F, FontStyle.Regular);
            txtSsid.Location = ScalePoint(25, 240);
            txtSsid.Size = ScaleSize(255, 26);

            btnGetSsid.Font = UiFont(12F, FontStyle.Regular);
            btnGetSsid.Location = ScalePoint(290, 239);
            btnGetSsid.Size = ScaleSize(90, 28);

            lblProfiles.Font = UiFont(11.5F, FontStyle.Regular);
            lblProfiles.Location = ScalePoint(25, 278);
            lblProfiles.Size = ScaleSize(355, 22);

            profileListBox.Font = UiFont(11.5F, FontStyle.Regular);
            profileListBox.Location = ScalePoint(25, 302);
            profileListBox.Size = ScaleSize(355, 110);

            btnRememberProfile.Font = UiFont(11.5F, FontStyle.Regular);
            btnRememberProfile.Location = ScalePoint(25, 420);
            btnRememberProfile.Size = ScaleSize(115, 28);

            btnToggleProfileAuto.Font = UiFont(11.5F, FontStyle.Regular);
            btnToggleProfileAuto.Location = ScalePoint(150, 420);
            btnToggleProfileAuto.Size = ScaleSize(120, 28);

            btnDeleteProfile.Font = UiFont(11.5F, FontStyle.Regular);
            btnDeleteProfile.Location = ScalePoint(280, 420);
            btnDeleteProfile.Size = ScaleSize(100, 28);

            chkAutoEnable.Font = UiFont(12F, FontStyle.Regular);
            chkAutoEnable.Location = ScalePoint(25, 462);
            chkAutoEnable.Size = ScaleSize(355, 28);

            chkAutoStart.Font = UiFont(12F, FontStyle.Regular);
            chkAutoStart.Location = ScalePoint(25, 494);
            chkAutoStart.Size = ScaleSize(355, 28);

            btnSave.Font = UiFont(12F, FontStyle.Bold);
            btnSave.Location = ScalePoint(190, 542);
            btnSave.Size = ScaleSize(90, 36);

            btnCancel.Font = UiFont(12F, FontStyle.Regular);
            btnCancel.Location = ScalePoint(290, 542);
            btnCancel.Size = ScaleSize(90, 36);

            ResumeLayout(false);
        }

        private float GetCurrentDpiScale()
        {
            try
            {
                float dpiRatio;
                using (Graphics graphics = IsHandleCreated ? CreateGraphics() : Graphics.FromHwnd(IntPtr.Zero))
                {
                    dpiRatio = graphics.DpiX / 96F;
                }

                Rectangle workArea;
                try
                {
                    Screen currentScreen = IsHandleCreated
                        ? Screen.FromHandle(Handle)
                        : (Owner != null ? Screen.FromHandle(Owner.Handle) : Screen.PrimaryScreen);
                    workArea = currentScreen.WorkingArea;
                }
                catch
                {
                    workArea = Screen.PrimaryScreen.WorkingArea;
                }

                float logicalWidth = workArea.Width / dpiRatio;
                float logicalHeight = workArea.Height / dpiRatio;

                float scaleByWidth = logicalWidth / ReferenceScreenWidth;
                float scaleByHeight = logicalHeight / ReferenceScreenHeight;
                float screenRatio = Math.Min(scaleByWidth, scaleByHeight);

                return Math.Max(1F, dpiRatio * screenRatio);
            }
            catch
            {
                return 1F;
            }
        }

        private int ScaleInt(int value)
        {
            return (int)Math.Round(value * dpiScale);
        }

        private Point ScalePoint(int x, int y)
        {
            return new Point(ScaleInt(x), ScaleInt(y));
        }

        private Size ScaleSize(int width, int height)
        {
            return new Size(Math.Max(1, ScaleInt(width)), Math.Max(1, ScaleInt(height)));
        }

        private Font UiFont(float pixelSize, FontStyle style, string family = "Microsoft YaHei UI")
        {
            return new Font(family, Math.Max(1F, pixelSize * dpiScale), style, GraphicsUnit.Pixel);
        }

        private async Task LoadAdaptersAsync()
        {
            if (loadingAdapters || IsDisposed) return;
            loadingAdapters = true;
            refreshAdaptersButton.Enabled = false;
            try
            {
                List<AdapterChoice> adapters = await Task.Run(() => GatewayManager.GetAdapterChoices());
                if (IsDisposed || Disposing) return;
                string selectedId = GatewayManager.GetConfigInterfaceId();
                adapterSelector.BeginUpdate();
                adapterSelector.Items.Clear();
                adapterSelector.Items.Add(new AdapterChoice { Id = "" });
                foreach (AdapterChoice adapter in adapters) adapterSelector.Items.Add(adapter);
                int selectedIndex = 0;
                bool selectedFound = string.IsNullOrEmpty(selectedId);
                for (int index = 0; index < adapterSelector.Items.Count; index++)
                {
                    AdapterChoice choice = adapterSelector.Items[index] as AdapterChoice;
                    if (choice != null && string.Equals(choice.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIndex = index;
                        selectedFound = true;
                        break;
                    }
                }
                if (!selectedFound)
                {
                    adapterSelector.Items.Add(new AdapterChoice
                    {
                        Id = selectedId,
                        Name = "已保存网卡（当前未找到）",
                        IsWifi = true,
                        IsAvailable = false
                    });
                    selectedIndex = adapterSelector.Items.Count - 1;
                }
                adapterSelector.SelectedIndex = selectedIndex;
                adapterSelector.EndUpdate();
                UpdateAdapterControls();
            }
            finally
            {
                loadingAdapters = false;
                if (!IsDisposed && !Disposing) refreshAdaptersButton.Enabled = true;
            }
        }

        private void UpdateAdapterControls()
        {
            AdapterChoice choice = adapterSelector.SelectedItem as AdapterChoice;
            bool explicitAdapter = choice != null && !string.IsNullOrEmpty(choice.Id);
            txtSsid.Enabled = !explicitAdapter || choice.IsWifi;
            btnGetSsid.Enabled = !explicitAdapter || choice.IsWifi;
            if (explicitAdapter && !choice.IsWifi)
            {
                txtSsid.Text = string.Empty;
                adapterHint.Text = "已选择有线网卡；SSID 限制会自动清空。";
            }
            else
            {
                adapterHint.Text = explicitAdapter ? "已选择指定网卡；自动切换只作用于此网卡。" : "自动选择活动网卡（兼容旧设置）。";
            }
        }

        private async void BtnGetSsid_Click(object sender, EventArgs e)
        {
            btnGetSsid.Enabled = false;
            string ssid = await Task.Run(() => GatewayManager.GetActiveWifiSsid());
            if (IsDisposed || Disposing) return;
            btnGetSsid.Enabled = true;
            if (string.IsNullOrEmpty(ssid))
            {
                MessageBox.Show(this, "未能检测到已连接的 Wi-Fi。请确认已开启 Wi-Fi 并连入网络。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                txtSsid.Text = ssid;
            }
        }

        private void RefreshProfileList(int selectIndex)
        {
            profileListBox.BeginUpdate();
            profileListBox.Items.Clear();
            foreach (RememberedNetworkProfile profile in rememberedProfiles)
            {
                profileListBox.Items.Add(profile);
            }
            if (selectIndex >= 0 && selectIndex < profileListBox.Items.Count)
            {
                profileListBox.SelectedIndex = selectIndex;
            }
            profileListBox.EndUpdate();
            UpdateProfileButtons();
        }

        private void UpdateProfileButtons()
        {
            bool hasSelection = profileListBox.SelectedItem is RememberedNetworkProfile;
            btnToggleProfileAuto.Enabled = hasSelection;
            btnDeleteProfile.Enabled = hasSelection;
        }

        private void ProfileListBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateProfileButtons();
            RememberedNetworkProfile selected = profileListBox.SelectedItem as RememberedNetworkProfile;
            if (selected == null) return;
            txtIp.Text = selected.GatewayIp ?? string.Empty;
            txtIpv6.Text = selected.GatewayIpv6 ?? string.Empty;
            if (selected.IsWifi)
            {
                txtSsid.Text = selected.Ssid ?? string.Empty;
            }
            else
            {
                txtSsid.Text = string.Empty;
            }
        }

        private bool TryValidateGatewayInputs(out string ip, out string ipv6)
        {
            ip = txtIp.Text.Trim();
            ipv6 = txtIpv6.Text.Trim();
            if (string.IsNullOrEmpty(ip) || !IPAddress.TryParse(ip, out var ipv4Addr) || ipv4Addr.AddressFamily != AddressFamily.InterNetwork)
            {
                MessageBox.Show(this, "请输入有效的旁路由 IPv4 地址！", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            if (!string.IsNullOrEmpty(ipv6))
            {
                string normalizedIpv6;
                string ipv6Error;
                if (!GatewayManager.TryNormalizeGatewayIpv6Input(ipv6, out normalizedIpv6, out ipv6Error))
                {
                    MessageBox.Show(this, ipv6Error, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
                ipv6 = normalizedIpv6;
            }

            return true;
        }

        private bool UpsertInputIntoRememberedProfiles(string ip, string ipv6, AdapterChoice choice, string ssid, bool showMissingTargetTip)
        {
            bool explicitWired = choice != null && !string.IsNullOrEmpty(choice.Id) && !choice.IsWifi;
            bool hasSsid = !explicitWired && !string.IsNullOrEmpty(ssid);
            if (!hasSsid && !explicitWired)
            {
                if (showMissingTargetTip)
                {
                    MessageBox.Show(this, "请输入或获取 Wi-Fi SSID，或先选择指定有线网卡。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return false;
            }

            bool existingAutoEnable = true;
            foreach (RememberedNetworkProfile existing in rememberedProfiles)
            {
                if (hasSsid ? (existing.IsWifi && string.Equals(existing.Ssid, ssid, StringComparison.Ordinal))
                            : (!existing.IsWifi && string.Equals(existing.InterfaceId, choice.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    existingAutoEnable = existing.AutoEnable;
                    break;
                }
            }

            GatewayManager.UpsertRememberedProfile(rememberedProfiles, new RememberedNetworkProfile
            {
                Ssid = hasSsid ? ssid : string.Empty,
                InterfaceId = choice == null ? string.Empty : (choice.Id ?? string.Empty),
                InterfaceAlias = choice == null ? string.Empty : (choice.Name ?? string.Empty),
                IsWifi = hasSsid,
                GatewayIp = ip,
                GatewayIpv6 = ipv6,
                AutoEnable = existingAutoEnable
            });
            return true;
        }

        private void BtnRememberProfile_Click(object sender, EventArgs e)
        {
            string ip;
            string ipv6;
            if (!TryValidateGatewayInputs(out ip, out ipv6)) return;

            AdapterChoice choice = adapterSelector.SelectedItem as AdapterChoice;
            string ssid = choice != null && !string.IsNullOrEmpty(choice.Id) && !choice.IsWifi ? string.Empty : txtSsid.Text.Trim();
            if (!UpsertInputIntoRememberedProfiles(ip, ipv6, choice, ssid, true)) return;

            int selectIndex = rememberedProfiles.FindIndex(p =>
                !string.IsNullOrEmpty(ssid)
                    ? (p.IsWifi && string.Equals(p.Ssid, ssid, StringComparison.Ordinal))
                    : (!p.IsWifi && choice != null && string.Equals(p.InterfaceId, choice.Id, StringComparison.OrdinalIgnoreCase)));
            RefreshProfileList(selectIndex);
        }

        private void BtnToggleProfileAuto_Click(object sender, EventArgs e)
        {
            int index = profileListBox.SelectedIndex;
            if (index < 0 || index >= rememberedProfiles.Count) return;
            rememberedProfiles[index].AutoEnable = !rememberedProfiles[index].AutoEnable;
            RefreshProfileList(index);
        }

        private void BtnDeleteProfile_Click(object sender, EventArgs e)
        {
            int index = profileListBox.SelectedIndex;
            if (index < 0 || index >= rememberedProfiles.Count) return;
            RememberedNetworkProfile removed = rememberedProfiles[index];
            rememberedProfiles.RemoveAt(index);
            if (removed.IsWifi && string.Equals(removed.Ssid, txtSsid.Text.Trim(), StringComparison.Ordinal))
            {
                txtSsid.Text = string.Empty;
            }
            int nextIndex = Math.Min(index, rememberedProfiles.Count - 1);
            RefreshProfileList(nextIndex);
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            string ip;
            string ipv6;
            if (!TryValidateGatewayInputs(out ip, out ipv6)) return;

            try
            {
                AdapterChoice choice = adapterSelector.SelectedItem as AdapterChoice;
                string interfaceId = choice == null ? string.Empty : choice.Id;
                string ssid = choice != null && !string.IsNullOrEmpty(choice.Id) && !choice.IsWifi ? string.Empty : txtSsid.Text.Trim();
                UpsertInputIntoRememberedProfiles(ip, ipv6, choice, ssid, false);
                GatewayManager.SaveSettings(ip, ipv6, ssid, chkAutoEnable.Checked, chkAutoStart.Checked, interfaceId);
                GatewayManager.SaveRememberedProfiles(rememberedProfiles);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存设置失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }
    }

    internal static class GatewayManager
    {
        private const string RegistryPath = "Software\\YuanxinGatewaySwitch";
        private const string DefaultGatewayIp = "192.168.30.153";
        private const string DefaultGatewayIpv6 = "fe80::20c:29ff:fe2b:cd7d";
        public static bool TryNormalizeGatewayIpv6Input(string value, out string normalized, out string error)
        {
            normalized = string.Empty;
            error = string.Empty;

            string candidate = (value ?? string.Empty).Trim();
            if (candidate.Length == 0)
            {
                return true;
            }

            if (candidate.StartsWith("[") && candidate.Contains("]"))
            {
                int endBracket = candidate.IndexOf(']');
                candidate = candidate.Substring(1, endBracket - 1).Trim();
            }

            int slashIndex = candidate.IndexOf('/');
            if (slashIndex >= 0)
            {
                string prefixText = candidate.Substring(slashIndex + 1).Trim();
                candidate = candidate.Substring(0, slashIndex).Trim();
                int prefixLength;
                if (prefixText.Length > 0 && (!int.TryParse(prefixText, out prefixLength) || prefixLength < 0 || prefixLength > 128))
                {
                    error = "IPv6 前缀长度需在 0 到 128 之间。";
                    return false;
                }
            }

            int zoneIndex = candidate.IndexOf('%');
            if (zoneIndex >= 0)
            {
                candidate = candidate.Substring(0, zoneIndex).Trim();
            }

            IPAddress ipv6Address;
            if (!IPAddress.TryParse(candidate, out ipv6Address) || ipv6Address.AddressFamily != AddressFamily.InterNetworkV6)
            {
                error = "请输入有效的旁路由 IPv6 地址。\n可填: fe80::20c:29ff:fe2b:cd7d\n也兼容: fe80::20c:29ff:fe2b:cd7d/64";
                return false;
            }

            normalized = ipv6Address.ToString();
            return true;
        }

        public static string GetActiveWifiSsid()
        {
            string interfaceId;
            return GetActiveWifiSsid(out interfaceId);
        }

        private static string GetActiveWifiSsid(out string interfaceId)
        {
            interfaceId = null;
            try
            {
                string output = RunCommand("netsh.exe", "wlan show interfaces", 5000);
                string[] lines = output.Split(new[] { "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("GUID", StringComparison.OrdinalIgnoreCase))
                    {
                        int separator = trimmed.IndexOf(':');
                        if (separator >= 0) interfaceId = trimmed.Substring(separator + 1).Trim().Trim('{', '}');
                    }
                    if (trimmed.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) && !trimmed.Contains("BSSID"))
                    {
                        int separator = trimmed.IndexOf(':');
                        if (separator >= 0)
                        {
                            return trimmed.Substring(separator + 1).Trim();
                        }
                    }
                }
            }
            catch {}
            return null;
        }

        public static string GetConfigGatewayIp()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
            {
                if (key != null)
                {
                    return Convert.ToString(key.GetValue("ConfigGatewayIp", DefaultGatewayIp));
                }
            }
            return DefaultGatewayIp;
        }

        public static string GetConfigGatewayIpv6()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
            {
                if (key != null)
                {
                    return Convert.ToString(key.GetValue("ConfigGatewayIpv6", DefaultGatewayIpv6));
                }
            }
            return DefaultGatewayIpv6;
        }

        public static string GetConfigSsid()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
            {
                if (key != null)
                {
                    return Convert.ToString(key.GetValue("ConfigSsid", ""));
                }
            }
            return "";
        }

        public static string GetConfigInterfaceId()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
            {
                if (key != null)
                {
                    return Convert.ToString(key.GetValue("ConfigInterfaceId", ""));
                }
            }
            return "";
        }

        private const string RememberedProfilesValueName = "SavedNetworkProfiles";

        public static bool HasSavedRememberedProfiles()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
            {
                return key != null && key.GetValue(RememberedProfilesValueName, null) != null;
            }
        }

        public static List<RememberedNetworkProfile> GetRememberedProfiles()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
            {
                if (key != null)
                {
                    object raw = key.GetValue(RememberedProfilesValueName, null);
                    if (raw != null)
                    {
                        return DeserializeRememberedProfiles(Convert.ToString(raw));
                    }
                }
            }

            List<RememberedNetworkProfile> migrated = new List<RememberedNetworkProfile>();
            string legacySsid = GetConfigSsid();
            if (!string.IsNullOrEmpty(legacySsid))
            {
                string legacyIp = GetConfigGatewayIp();
                if (!string.IsNullOrEmpty(legacyIp))
                {
                    migrated.Add(new RememberedNetworkProfile
                    {
                        Ssid = legacySsid.Trim(),
                        InterfaceId = GetConfigInterfaceId(),
                        InterfaceAlias = string.Empty,
                        IsWifi = true,
                        GatewayIp = legacyIp.Trim(),
                        GatewayIpv6 = GetNormalizedConfigGatewayIpv6(),
                        AutoEnable = true
                    });
                }
            }
            return migrated;
        }

        public static void SaveRememberedProfiles(List<RememberedNetworkProfile> profiles)
        {
            List<RememberedNetworkProfile> normalized = NormalizeRememberedProfiles(profiles);
            string json = SerializeRememberedProfiles(normalized);
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            {
                key.SetValue(RememberedProfilesValueName, json, RegistryValueKind.String);
            }
        }

        internal static string SerializeRememberedProfiles(List<RememberedNetworkProfile> profiles)
        {
            List<RememberedNetworkProfile> list = NormalizeRememberedProfiles(profiles);
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(List<RememberedNetworkProfile>));
            using (MemoryStream stream = new MemoryStream())
            {
                serializer.WriteObject(stream, list);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        internal static List<RememberedNetworkProfile> DeserializeRememberedProfiles(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new List<RememberedNetworkProfile>();
            }
            try
            {
                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(List<RememberedNetworkProfile>));
                using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                {
                    List<RememberedNetworkProfile> parsed = serializer.ReadObject(stream) as List<RememberedNetworkProfile>;
                    return NormalizeRememberedProfiles(parsed);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("DeserializeRememberedProfiles failed: " + ex.Message);
                return new List<RememberedNetworkProfile>();
            }
        }

        internal static List<RememberedNetworkProfile> NormalizeRememberedProfiles(List<RememberedNetworkProfile> profiles)
        {
            List<RememberedNetworkProfile> result = new List<RememberedNetworkProfile>();
            if (profiles == null) return result;
            foreach (RememberedNetworkProfile item in profiles)
            {
                if (item == null) continue;
                UpsertRememberedProfile(result, item);
            }
            return result;
        }

        internal static bool UpsertRememberedProfile(List<RememberedNetworkProfile> profiles, RememberedNetworkProfile incoming)
        {
            if (profiles == null || incoming == null) return false;
            string ssid = (incoming.Ssid ?? string.Empty).Trim();
            string interfaceId = (incoming.InterfaceId ?? string.Empty).Trim();
            string gatewayIp = (incoming.GatewayIp ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(gatewayIp)) return false;

            bool isWifi = incoming.IsWifi || !string.IsNullOrEmpty(ssid);
            if (isWifi && string.IsNullOrEmpty(ssid)) return false;
            if (!isWifi && string.IsNullOrEmpty(interfaceId)) return false;

            string normalizedIpv6 = string.Empty;
            if (!string.IsNullOrWhiteSpace(incoming.GatewayIpv6))
            {
                string parsedIpv6;
                string error;
                if (TryNormalizeGatewayIpv6Input(incoming.GatewayIpv6, out parsedIpv6, out error))
                {
                    normalizedIpv6 = parsedIpv6;
                }
            }

            RememberedNetworkProfile existing = null;
            foreach (RememberedNetworkProfile candidate in profiles)
            {
                if (isWifi)
                {
                    if (candidate.IsWifi && string.Equals(candidate.Ssid, ssid, StringComparison.Ordinal))
                    {
                        existing = candidate;
                        break;
                    }
                }
                else
                {
                    if (!candidate.IsWifi && string.Equals(candidate.InterfaceId, interfaceId, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = candidate;
                        break;
                    }
                }
            }

            if (existing != null)
            {
                existing.Ssid = isWifi ? ssid : string.Empty;
                existing.IsWifi = isWifi;
                if (!string.IsNullOrEmpty(interfaceId)) existing.InterfaceId = interfaceId;
                if (!string.IsNullOrEmpty(incoming.InterfaceAlias)) existing.InterfaceAlias = incoming.InterfaceAlias.Trim();
                existing.GatewayIp = gatewayIp;
                existing.GatewayIpv6 = normalizedIpv6;
                existing.AutoEnable = incoming.AutoEnable;
                return false;
            }

            profiles.Add(new RememberedNetworkProfile
            {
                Ssid = isWifi ? ssid : string.Empty,
                InterfaceId = interfaceId,
                InterfaceAlias = (incoming.InterfaceAlias ?? string.Empty).Trim(),
                IsWifi = isWifi,
                GatewayIp = gatewayIp,
                GatewayIpv6 = normalizedIpv6,
                AutoEnable = incoming.AutoEnable
            });
            return true;
        }

        internal static RememberedNetworkProfile FindMatchingProfile(WifiConfig observed, List<RememberedNetworkProfile> profiles)
        {
            if (observed == null || profiles == null || profiles.Count == 0) return null;

            if (observed.IsWifi)
            {
                if (string.IsNullOrEmpty(observed.Ssid)) return null;
                RememberedNetworkProfile ssidFallback = null;
                foreach (RememberedNetworkProfile profile in profiles)
                {
                    if (profile == null || !profile.IsWifi) continue;
                    if (!string.Equals(profile.Ssid, observed.Ssid, StringComparison.Ordinal)) continue;
                    if (!string.IsNullOrEmpty(profile.InterfaceId) &&
                        string.Equals(profile.InterfaceId, observed.InterfaceId, StringComparison.OrdinalIgnoreCase))
                    {
                        return profile;
                    }
                    if (ssidFallback == null) ssidFallback = profile;
                }
                return ssidFallback;
            }

            if (string.IsNullOrEmpty(observed.InterfaceId)) return null;
            foreach (RememberedNetworkProfile profile in profiles)
            {
                if (profile == null || profile.IsWifi) continue;
                if (string.Equals(profile.InterfaceId, observed.InterfaceId, StringComparison.OrdinalIgnoreCase))
                {
                    return profile;
                }
            }
            return null;
        }

        internal static bool IsAutoEnableEligible(bool hasOriginal, WifiConfig observed,
            RememberedNetworkProfile matchedProfile, bool hasSavedProfilesKey, string legacyConfigSsid)
        {
            if (hasOriginal || observed == null || !observed.IsConnected) return false;
            if (observed.IsWifi && string.IsNullOrEmpty(observed.Ssid)) return false;
            if (matchedProfile != null) return matchedProfile.AutoEnable;
            return !hasSavedProfilesKey && string.IsNullOrEmpty(legacyConfigSsid);
        }

        public static void RememberNetwork(WifiConfig network, string gatewayIp, string gatewayIpv6)
        {
            if (network == null || string.IsNullOrWhiteSpace(gatewayIp)) return;
            if (network.IsWifi && string.IsNullOrEmpty(network.Ssid)) return;
            if (!network.IsWifi && string.IsNullOrEmpty(network.InterfaceId)) return;

            List<RememberedNetworkProfile> profiles = GetRememberedProfiles();
            RememberedNetworkProfile existing = FindMatchingProfile(network, profiles);
            bool autoEnable = existing != null ? existing.AutoEnable : true;
            UpsertRememberedProfile(profiles, new RememberedNetworkProfile
            {
                Ssid = network.IsWifi ? network.Ssid : string.Empty,
                InterfaceId = network.InterfaceId ?? string.Empty,
                InterfaceAlias = network.InterfaceAlias ?? string.Empty,
                IsWifi = network.IsWifi,
                GatewayIp = gatewayIp.Trim(),
                GatewayIpv6 = gatewayIpv6 ?? string.Empty,
                AutoEnable = autoEnable
            });
            SaveRememberedProfiles(profiles);
        }

        private static string NormalizeGatewayIpv6Value(string raw, bool throwOnInvalid)
        {
            string normalized;
            string error;
            if (!TryNormalizeGatewayIpv6Input(raw, out normalized, out error))
            {
                if (throwOnInvalid)
                {
                    throw new InvalidOperationException(error);
                }
                return string.Empty;
            }
            return normalized;
        }

        private static readonly string[] VirtualAdapterKeywords =
        {
            "virtual", "pseudo", "loopback", "hyper-v", "wsl", "vmware",
            "virtualbox", "vpn", "wintun", "wireguard", "tap-", "tun ",
            "tailscale", "clash", "mihomo", "zerotier", "sing-box", "nekoray", "utun"
        };

        private static bool IsVirtualOrTunnelAdapter(NetworkInterface item)
        {
            string description = (item.Description ?? string.Empty).ToLowerInvariant();
            string name = (item.Name ?? string.Empty).ToLowerInvariant();
            foreach (string keyword in VirtualAdapterKeywords)
            {
                if (description.Contains(keyword) || name.Contains(keyword))
                {
                    return true;
                }
            }
            return false;
        }

        public static List<AdapterChoice> GetAdapterChoices()
        {
            List<AdapterChoice> choices = new List<AdapterChoice>();
            foreach (NetworkInterface item in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (item.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                    item.NetworkInterfaceType != NetworkInterfaceType.Ethernet)
                {
                    continue;
                }

                if (IsVirtualOrTunnelAdapter(item))
                {
                    continue;
                }

                choices.Add(new AdapterChoice
                {
                    Id = item.Id,
                    Name = item.Name,
                    IsWifi = item.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
                    IsAvailable = true,
                    IsConnected = item.OperationalStatus == OperationalStatus.Up
                });
            }

            choices.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
            return choices;
        }

        public static bool GetConfigAutoEnable()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
            {
                if (key != null)
                {
                    return Convert.ToInt32(key.GetValue("ConfigAutoEnable", 1)) == 1;
                }
            }
            return true;
        }

        public const string AutoStartTaskName = "GatewaySwitch";

        public static bool IsAutoStartTaskConfigured()
        {
            try
            {
                RunCommand("schtasks.exe", string.Format("/query /tn \"{0}\"", AutoStartTaskName), 5000);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool GetConfigAutoStart()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
            {
                if (key != null)
                {
                    object val = key.GetValue("ConfigAutoStart", null);
                    if (val != null)
                    {
                        return Convert.ToInt32(val) == 1;
                    }
                }
            }
            return IsAutoStartTaskConfigured();
        }

        public static void SetAutoStart(bool enable)
        {
            if (enable)
            {
                string exePath = Application.ExecutablePath;
                string action = QuoteWindowsCommandLineArgument(exePath) + " --minimized";
                string args = string.Format("/create /tn \"{0}\" /tr {1} /sc onlogon /rl highest /f",
                    AutoStartTaskName, QuoteWindowsCommandLineArgument(action));
                RunCommand("schtasks.exe", args, 5000);
            }
            else
            {
                try
                {
                    if (IsAutoStartTaskConfigured())
                    {
                        string args = string.Format("/delete /tn \"{0}\" /f", AutoStartTaskName);
                        RunCommand("schtasks.exe", args, 5000);
                    }
                }
                catch (Exception ex)
                {
                    if (!ex.Message.Contains("cannot find") && !ex.Message.Contains("找不到"))
                    {
                        throw;
                    }
                }
            }
        }

        public static void SaveSettings(string ip, string ipv6, string ssid, bool autoEnable)
        {
            SaveSettings(ip, ipv6, ssid, autoEnable, GetConfigAutoStart());
        }

        public static void SaveSettings(string ip, string ipv6, string ssid, bool autoEnable, bool autoStart)
        {
            SaveSettings(ip, ipv6, ssid, autoEnable, autoStart, GetConfigInterfaceId());
        }

        public static void SaveSettings(string ip, string ipv6, string ssid, bool autoEnable, bool autoStart, string interfaceId)
        {
            SetAutoStart(autoStart);
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            {
                key.SetValue("ConfigGatewayIp", ip ?? string.Empty, RegistryValueKind.String);
                key.SetValue("ConfigGatewayIpv6", ipv6 ?? string.Empty, RegistryValueKind.String);
                key.SetValue("ConfigSsid", ssid ?? string.Empty, RegistryValueKind.String);
                key.SetValue("ConfigAutoEnable", autoEnable ? 1 : 0, RegistryValueKind.DWord);
                key.SetValue("ConfigAutoStart", autoStart ? 1 : 0, RegistryValueKind.DWord);
                key.SetValue("ConfigInterfaceId", interfaceId ?? string.Empty, RegistryValueKind.String);
            }
        }

        public static WifiConfig GetCurrentNetworkConfig()
        {
            string interfaceId;
            string ssid = GetActiveWifiSsid(out interfaceId);
            string configuredInterfaceId = GetConfigInterfaceId();
            if (!string.IsNullOrEmpty(configuredInterfaceId))
            {
                return GetCurrentNetworkConfig(ssid, interfaceId, configuredInterfaceId);
            }
            return GetCurrentNetworkConfig(ssid, interfaceId);
        }

        private static WifiConfig GetCurrentNetworkConfig(string activeSsid, string activeInterfaceId,
            string requiredInterfaceId = null)
        {
            List<WifiConfig> candidates = new List<WifiConfig>();

            foreach (NetworkInterface item in NetworkInterface.GetAllNetworkInterfaces())
            {
                bool selectedInterface = requiredInterfaceId != null;
                if (selectedInterface && !string.Equals(item.Id, requiredInterfaceId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!selectedInterface && item.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (item.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 && 
                    item.NetworkInterfaceType != NetworkInterfaceType.Ethernet)
                {
                    continue;
                }

                if (IsVirtualOrTunnelAdapter(item))
                {
                    continue;
                }

                IPInterfaceProperties props = item.GetIPProperties();
                IPv4InterfaceProperties ipv4Props = props.GetIPv4Properties();
                if (ipv4Props == null)
                {
                    continue;
                }

                string address = null;
                string networkAddress = null;
                foreach (UnicastIPAddressInformation ip in props.UnicastAddresses)
                {
                    if (ip.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        address = ip.Address.ToString();
                        byte[] addressBytes = ip.Address.GetAddressBytes();
                        byte[] maskBytes = ip.IPv4Mask.GetAddressBytes();
                        for (int position = 0; position < addressBytes.Length; position++)
                        {
                            addressBytes[position] &= maskBytes[position];
                        }
                        networkAddress = new IPAddress(addressBytes) + "/" + ip.IPv4Mask;
                        break;
                    }
                }

                if (!selectedInterface && string.IsNullOrEmpty(address))
                {
                    continue;
                }

                WifiConfig config = new WifiConfig();
                config.InterfaceAlias = item.Name;
                config.InterfaceId = item.Id;
                config.InterfaceIndex = ipv4Props.Index;
                config.IPv4Address = address;
                config.IsConnected = item.OperationalStatus == OperationalStatus.Up;
                config.NetworkAddress = networkAddress;
                config.IsDnsDhcp = true;
                config.IsIpv6DnsDhcp = true;
                config.IsWifi = item.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                config.SupportsIpv6 = item.Supports(NetworkInterfaceComponent.IPv6);
                config.Ssid = config.IsWifi && string.Equals(item.Id.Trim('{', '}'), activeInterfaceId, StringComparison.OrdinalIgnoreCase) ? activeSsid : null;

                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + item.Id))
                {
                    if (key != null)
                    {
                        string nameServer = key.GetValue("NameServer") as string;
                        config.IsDnsDhcp = string.IsNullOrEmpty(nameServer);
                    }
                }

                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\" + item.Id))
                {
                    if (key != null) config.IsIpv6DnsDhcp = string.IsNullOrEmpty(key.GetValue("NameServer") as string);
                }

                foreach (GatewayIPAddressInformation gateway in props.GatewayAddresses)
                {
                    if (gateway.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        config.Gateway = gateway.Address.ToString();
                    }
                    else if (gateway.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        string gatewayIpv6 = NormalizeAddressText(gateway.Address.ToString());
                        if (!string.IsNullOrEmpty(gatewayIpv6))
                        {
                            config.Ipv6Gateways.Add(gatewayIpv6);
                            if (string.IsNullOrEmpty(config.GatewayIpv6))
                            {
                                config.GatewayIpv6 = gatewayIpv6;
                            }
                        }
                    }
                }

                foreach (IPAddress dns in props.DnsAddresses)
                {
                    if (dns.AddressFamily == AddressFamily.InterNetwork ||
                        dns.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        string dnsText = NormalizeAddressText(dns.ToString());
                        if (!string.IsNullOrEmpty(dnsText) && !config.DnsServers.Contains(dnsText))
                        {
                            config.DnsServers.Add(dnsText);
                        }
                    }
                }

                candidates.Add(config);
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            if (requiredInterfaceId != null) return candidates[0];
            if (!string.IsNullOrEmpty(activeSsid))
            {
                foreach (WifiConfig candidate in candidates)
                {
                    if (candidate.IsWifi && !string.IsNullOrEmpty(candidate.Ssid))
                    {
                        return candidate;
                    }
                }
            }

            foreach (WifiConfig candidate in candidates)
            {
                if (candidate.IsWifi && (!string.IsNullOrEmpty(candidate.Gateway) || candidate.Ipv6Gateways.Count > 0))
                {
                    return candidate;
                }
            }

            foreach (WifiConfig candidate in candidates)
            {
                if (!string.IsNullOrEmpty(candidate.Gateway) || candidate.Ipv6Gateways.Count > 0)
                {
                    return candidate;
                }
            }

            return candidates[0];
        }

        public static bool IsTargetActive(string targetGateway)
        {
            return IsTargetActive(targetGateway, GetCurrentNetworkConfig());
        }

        public static NetworkSnapshot GetSnapshot()
        {
            string interfaceId;
            string ssid = GetActiveWifiSsid(out interfaceId);
            string configuredInterfaceId = GetConfigInterfaceId();
            WifiConfig current = string.IsNullOrEmpty(configuredInterfaceId)
                ? GetCurrentNetworkConfig(ssid, interfaceId)
                : GetCurrentNetworkConfig(ssid, interfaceId, configuredInterfaceId);
            bool hasOriginal = OriginalExists();
            OriginalConfig original = hasOriginal ? LoadOriginal() : null;
            WifiConfig managed = hasOriginal ? GetOriginalNetwork(original, ssid, interfaceId) : null;
            WifiConfig observed = hasOriginal ? managed : current;
            bool known = observed != null && (!observed.IsConnected ||
                !observed.IsWifi || !string.IsNullOrEmpty(observed.Ssid));
            bool canMaintain = hasOriginal && known && managed.IsConnected && IsSameNetwork(original, managed);
            List<RememberedNetworkProfile> profiles = GetRememberedProfiles();
            bool hasSavedProfilesKey = HasSavedRememberedProfiles();
            RememberedNetworkProfile matchedProfile = FindMatchingProfile(observed, profiles);
            string defaultGateway = GetConfigGatewayIp();
            string targetGateway = matchedProfile != null && !string.IsNullOrEmpty(matchedProfile.GatewayIp)
                ? matchedProfile.GatewayIp
                : defaultGateway;
            string targetGateway6Raw = matchedProfile != null
                ? (matchedProfile.GatewayIpv6 ?? string.Empty)
                : GetConfigGatewayIpv6();
            string activeTarget = hasOriginal ? original.TargetGateway : targetGateway;
            string activeTarget6 = hasOriginal ? original.TargetGatewayIpv6 :
                (observed != null && !observed.SupportsIpv6 ? string.Empty : NormalizeGatewayIpv6Value(targetGateway6Raw, false));
            bool isActive = IsTargetActive(activeTarget, observed, activeTarget6);
            string legacySsid = GetConfigSsid();
            return new NetworkSnapshot
            {
                Ssid = ssid,
                Network = observed,
                GatewayIp = activeTarget,
                GatewayIpv6 = activeTarget6,
                ConfigSsid = matchedProfile != null && matchedProfile.IsWifi ? matchedProfile.Ssid : legacySsid,
                MatchedProfile = matchedProfile,
                AutoEnable = GetConfigAutoEnable(),
                AutoEnableEligible = IsAutoEnableEligible(hasOriginal, observed, matchedProfile, hasSavedProfilesKey, legacySsid),
                HasOriginal = hasOriginal,
                IsActive = isActive,
                NetworkStateKnown = known,
                NetworkKey = observed == null ? "missing" : observed.InterfaceId + "|" + observed.IsConnected + "|" + observed.Ssid + "|" + observed.NetworkAddress,
                NeedsRestore = hasOriginal && known && !canMaintain,
                CanMaintain = canMaintain,
                HasCompetingDefaultRoute = canMaintain && HasCompetingDefaultRoute(activeTarget, managed, activeTarget6)
            };
        }

        public static void RepairTarget(string targetGateway)
        {
            OriginalConfig original = LoadOriginal();
            WifiConfig current = RequireManagedNetwork(original, targetGateway);
            try
            {
                RunStableRouteRepair(
                    () =>
                    {
                        RequireManagedNetwork(original, targetGateway);
                        EnsureNetworkUnchanged(current);
                    },
                    () => RepairTargetRoutesNative(current.InterfaceIndex, original.TargetGateway, original.TargetGatewayIpv6),
                    () => !HasCompetingDefaultRoute(original.TargetGateway, current, original.TargetGatewayIpv6),
                    () => VerifyApplied(current.InterfaceIndex, original.TargetGateway, original.TargetGatewayIpv6),
                    phase => LogRouteSnapshot(current.InterfaceIndex, phase),
                    () => Thread.Sleep(400));
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("RepairTarget failed: " + ex);
                throw;
            }
        }

        internal static void RunStableRouteRepair(Action ensureNetwork, Action repair, Func<bool> routesStable,
            Action verify, Action<string> record, Action wait)
        {
            // Retry only observed route drift. Permission, DNS and identity errors must fail immediately.
            Stopwatch timer = Stopwatch.StartNew();
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                if (attempt > 1 && timer.Elapsed.TotalSeconds >= 15) break;
                ensureNetwork();
                record("before repair " + attempt);
                repair();
                bool stable = true;
                for (int observation = 0; observation < 3; observation++)
                {
                    wait();
                    ensureNetwork();
                    if (!routesStable())
                    {
                        stable = false;
                        break;
                    }
                }
                record("after repair " + attempt);
                if (!stable) continue;
                try
                {
                    verify();
                }
                catch (Exception ex)
                {
                    DiagnosticLog.Write("Route verification failed: " + ex);
                    ensureNetwork();
                    if (routesStable()) throw;
                    continue;
                }
                ensureNetwork();
                return;
            }
            throw new InvalidOperationException("默认路由冲突持续存在，原始备份已保留。");
        }

        private static void LogRouteSnapshot(int interfaceIndex, string phase)
        {
            try
            {
                List<RouteEntry> routes = NativeNetwork.GetDefaultRoutes(interfaceIndex);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine(phase);
                sb.AppendLine("\"Store\",\"InterfaceIndex\",\"DestinationPrefix\",\"NextHop\",\"Protocol\",\"RouteMetric\"");
                foreach (RouteEntry r in routes)
                {
                    sb.AppendFormat("\"{0}\",\"{1}\",\"{2}\",\"{3}\",\"{4}\",\"{5}\"",
                        r.PolicyStore, r.InterfaceIndex, r.DestinationPrefix, r.NextHop, r.Protocol, r.Metric);
                    sb.AppendLine();
                }
                DiagnosticLog.Write(sb.ToString().TrimEnd());
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write(phase + " snapshot unavailable: " + ex.Message);
            }
        }

        private static WifiConfig GetOriginalNetwork(OriginalConfig original, string ssid, string wifiInterfaceId)
        {
            string savedId = original.InterfaceId;
            if (string.IsNullOrEmpty(savedId))
            {
                foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (string.Equals(adapter.Name, original.InterfaceAlias, StringComparison.OrdinalIgnoreCase))
                    {
                        savedId = adapter.Id;
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(savedId)) return null;
            return GetCurrentNetworkConfig(ssid, wifiInterfaceId, savedId);
        }

        private static WifiConfig RequireManagedNetwork(OriginalConfig original, string targetGateway)
        {
            string wifiInterfaceId;
            string ssid = GetActiveWifiSsid(out wifiInterfaceId);
            WifiConfig current = GetOriginalNetwork(original, ssid, wifiInterfaceId);
            if (!OriginalExists() || !AddressesEqual(original.TargetGateway, targetGateway) ||
                current == null || !current.IsConnected || !IsSameNetwork(original, current) ||
                (current.IsWifi && string.IsNullOrEmpty(current.Ssid)))
                throw new InvalidOperationException("备份网卡或网络已变化，已停止路由守护并保留备份。");
            return current;
        }

        public static bool HasPendingRestore()
        {
            return OriginalExists();
        }

        private static bool IsTargetActive(string targetGateway, WifiConfig current)
        {
            return IsTargetActive(targetGateway, current, GetNormalizedConfigGatewayIpv6());
        }

        private static bool IsTargetActive(string targetGateway, WifiConfig current, string targetGatewayIpv6)
        {
            if (current == null)
            {
                return false;
            }

            bool dnsMatch = ContainsAddress(current.DnsServers, targetGateway);
            if (!dnsMatch) return false;

            if (!string.IsNullOrEmpty(targetGatewayIpv6) && !ContainsAddress(current.DnsServers, targetGatewayIpv6)) return false;
            bool gatewayMatch = AddressesEqual(current.Gateway, targetGateway) ||
                HasDefaultRoute(current.InterfaceIndex, "0.0.0.0/0", targetGateway);
            if (!string.IsNullOrEmpty(targetGatewayIpv6))
            {
                gatewayMatch = gatewayMatch && (ContainsAddress(current.Ipv6Gateways, targetGatewayIpv6) ||
                    HasDefaultRoute(current.InterfaceIndex, "::/0", targetGatewayIpv6));
                dnsMatch = dnsMatch && ContainsAddress(current.DnsServers, targetGatewayIpv6);
            }

            return gatewayMatch && dnsMatch;
        }

        public static void Enable(string targetGateway)
        {
            WifiConfig current = GetCurrentNetworkConfig();
            if (current == null)
            {
                throw new InvalidOperationException("没有检测到已连接的网络适配器。");
            }

            RememberedNetworkProfile matchedProfile = FindMatchingProfile(current, GetRememberedProfiles());
            string targetGatewayIpv6 = matchedProfile != null && AddressesEqual(matchedProfile.GatewayIp, targetGateway)
                ? NormalizeGatewayIpv6Value(matchedProfile.GatewayIpv6, true)
                : GetNormalizedConfigGatewayIpv6(true);
            if (!string.IsNullOrEmpty(targetGatewayIpv6) && !current.SupportsIpv6)
            {
                DiagnosticLog.Write("Adapter " + current.InterfaceAlias + " does not support IPv6; skipping IPv6 bypass gateway.");
                targetGatewayIpv6 = string.Empty;
            }
            if (OriginalExists()) throw new InvalidOperationException("存在尚未恢复的网络备份，请先恢复，不能覆盖原配置。");
            if (current.IsWifi && string.IsNullOrEmpty(current.Ssid)) throw new InvalidOperationException("无法确认当前 Wi-Fi，已停止修改网络。");
            if (string.IsNullOrEmpty(current.Gateway)) throw new InvalidOperationException("当前网络没有 IPv4 默认网关，请先恢复正常网络连接。");
            // Only the route Windows actually follows can hide the original gateway. A leftover
            // bypass entry with a worse metric is safe to back up over: ParseSavedRoutes filters it.
            if (AddressesEqual(current.Gateway, targetGateway) ||
                IsBypassInControl(NativeNetwork.GetDefaultRoutes(current.InterfaceIndex), targetGateway))
                throw new InvalidOperationException("当前已有目标旁路由默认路由，不能将旁路由配置再次备份为原网络。请先恢复原网络。");
            SaveOriginal(current, targetGateway, targetGatewayIpv6);

            bool applyStarted = false;
            try
            {
                EnsureNetworkUnchanged(current);
                applyStarted = true;
                ApplyEnableNative(current.InterfaceIndex, targetGateway, targetGatewayIpv6);
                VerifyApplied(current.InterfaceIndex, targetGateway, targetGatewayIpv6);
                try
                {
                    RememberNetwork(current, targetGateway, targetGatewayIpv6);
                }
                catch (Exception rememberError)
                {
                    DiagnosticLog.Write("RememberNetwork failed: " + rememberError.Message);
                }
            }
            catch (Exception applyError)
            {
                DiagnosticLog.Write("Enable failed: " + applyError);
                if (!applyStarted)
                {
                    ClearOriginal();
                    throw;
                }
                try
                {
                    Restore(targetGateway);
                }
                catch (Exception restoreError)
                {
                    DiagnosticLog.Write("Enable rollback failed: " + restoreError);
                    throw new InvalidOperationException("启用失败：" + applyError.Message + " 自动回滚未完成，备份已保留：" + restoreError.Message, applyError);
                }
                throw new InvalidOperationException("启用失败，已回滚原始配置：" + applyError.Message, applyError);
            }
        }

        private static void ApplyEnableNative(int interfaceIndex, string targetGateway, string targetGatewayIpv6)
        {
            string gwNorm = NormalizeAddressText(targetGateway);
            foreach (RouteEntry entry in NativeNetwork.GetDefaultRoutes(interfaceIndex, AddressFamily.InterNetwork))
            {
                NativeNetwork.DeleteRoute(entry);
            }
            NativeNetwork.CreateOrSetDefaultRoute(interfaceIndex, "0.0.0.0/0", targetGateway, 0);

            if (!string.IsNullOrEmpty(targetGatewayIpv6))
            {
                foreach (RouteEntry entry in NativeNetwork.GetDefaultRoutes(interfaceIndex, AddressFamily.InterNetworkV6))
                {
                    NativeNetwork.DeleteRoute(entry);
                }
                NativeNetwork.CreateOrSetDefaultRoute(interfaceIndex, "::/0", targetGatewayIpv6, 0);
            }

            SetDnsServersNative(interfaceIndex, false, new List<string> { targetGateway });
            if (!string.IsNullOrEmpty(targetGatewayIpv6))
            {
                SetDnsServersNative(interfaceIndex, true, new List<string> { targetGatewayIpv6 });
            }

            NativeNetwork.FlushDnsCache();

            // Clean up any competing IPv4 default route re-injected by DHCP during configuration.
            foreach (RouteEntry entry in NativeNetwork.GetDefaultRoutes(interfaceIndex, AddressFamily.InterNetwork))
            {
                if (!AddressesEqual(entry.NextHop, gwNorm))
                {
                    try { NativeNetwork.DeleteRoute(entry); } catch { }
                }
            }

            if (!string.IsNullOrEmpty(targetGatewayIpv6))
            {
                string gw6Norm = NormalizeAddressText(targetGatewayIpv6);
                foreach (RouteEntry entry in NativeNetwork.GetDefaultRoutes(interfaceIndex, AddressFamily.InterNetworkV6))
                {
                    if (!AddressesEqual(entry.NextHop, gw6Norm) && entry.Metric == 0)
                    {
                        try { NativeNetwork.DeleteRoute(entry); } catch { }
                    }
                }
            }
        }

        private static void RepairTargetRoutesNative(int interfaceIndex, string targetGateway, string targetGatewayIpv6)
        {
            RepairFamilyRoutesNative(interfaceIndex, "0.0.0.0/0", AddressFamily.InterNetwork, targetGateway);
            if (!string.IsNullOrEmpty(targetGatewayIpv6))
            {
                RepairFamilyRoutesNative(interfaceIndex, "::/0", AddressFamily.InterNetworkV6, targetGatewayIpv6);
            }

            RepairMissingTargetDns(
                GetInterfaceDnsAddresses(interfaceIndex),
                targetGateway,
                targetGatewayIpv6,
                () => SetDnsServersNative(interfaceIndex, false, new List<string> { targetGateway }),
                () => SetDnsServersNative(interfaceIndex, true, new List<string> { targetGatewayIpv6 }),
                () => NativeNetwork.FlushDnsCache());
        }

        internal static bool RepairMissingTargetDns(List<string> currentDns, string targetGateway, string targetGatewayIpv6,
            Action applyIpv4Dns, Action applyIpv6Dns, Action flushDns)
        {
            bool repaired = false;
            List<string> observedDns = currentDns ?? new List<string>();
            string target4 = NormalizeAddressText(targetGateway);
            if (!string.IsNullOrEmpty(target4) && !ContainsAddress(observedDns, target4))
            {
                applyIpv4Dns();
                repaired = true;
            }

            string target6 = NormalizeAddressText(targetGatewayIpv6);
            if (!string.IsNullOrEmpty(target6) && !ContainsAddress(observedDns, target6))
            {
                applyIpv6Dns();
                repaired = true;
            }

            if (repaired && flushDns != null)
            {
                flushDns();
            }
            return repaired;
        }

        private static void RepairFamilyRoutesNative(int interfaceIndex, string prefix, AddressFamily family, string target)
        {
            string targetNorm = NormalizeAddressText(target);
            List<RouteEntry> routes = NativeNetwork.GetDefaultRoutes(interfaceIndex, family);
            RouteEntry targetEntry = routes.Find(r => AddressesEqual(r.NextHop, targetNorm));
            if (targetEntry == null)
            {
                NativeNetwork.CreateOrSetDefaultRoute(interfaceIndex, prefix, target, 0);
                routes = NativeNetwork.GetDefaultRoutes(interfaceIndex, family);
                targetEntry = routes.Find(r => AddressesEqual(r.NextHop, targetNorm));
                if (targetEntry == null)
                {
                    throw new InvalidOperationException("未能建立目标路由，已保留其他默认路由。");
                }
            }
            else if (targetEntry.Metric != 0)
            {
                NativeNetwork.CreateOrSetDefaultRoute(interfaceIndex, prefix, target, 0);
            }

            // Only remove competing routes whose metric could actually preempt or tie with our target (metric 0).
            foreach (RouteEntry route in routes)
            {
                if (!AddressesEqual(route.NextHop, targetNorm) && route.Metric == 0)
                {
                    NativeNetwork.DeleteRoute(route);
                }
            }
        }

        public static void Restore(string targetGateway)
        {
            OriginalConfig original = LoadOriginal();
            if (original.InterfaceIndex <= 0 && string.IsNullOrEmpty(original.InterfaceId))
            {
                throw new InvalidOperationException("没有可恢复的备份配置。");
            }
            string wifiInterfaceId;
            string ssid = GetActiveWifiSsid(out wifiInterfaceId);
            WifiConfig current = GetOriginalNetwork(original, ssid, wifiInterfaceId);
            int index = current == null ? 0 : current.InterfaceIndex;
            if (index <= 0 || current == null)
            {
                throw new InvalidOperationException("原网卡不存在，已保留备份；不会修改其他网卡，请接回原网卡后重试。");
            }
            if (current.IsWifi && current.IsConnected && string.IsNullOrEmpty(current.Ssid))
            {
                throw new InvalidOperationException("无法确认当前 Wi-Fi，暂不恢复，备份已保留。");
            }
            bool sameNetwork = IsSameNetwork(original, current);
            bool restoreIpv6 = !string.IsNullOrEmpty(original.TargetGatewayIpv6) && current.SupportsIpv6;
            if (!sameNetwork && (!original.IsDnsDhcp || (restoreIpv6 && !original.IsIpv6DnsDhcp)))
            {
                throw new InvalidOperationException("网络已变化，不能将旧网络的静态 DNS 写入新网络。请回到原网络恢复，备份已保留。");
            }
            try
            {
                EnsureNetworkUnchanged(current);
                ApplyRestoreNative(original, index, sameNetwork, restoreIpv6);
                EnsureNetworkUnchanged(current);
                original.InterfaceId = current.InterfaceId;
                VerifyRestored(original, index, sameNetwork, restoreIpv6);
                EnsureNetworkUnchanged(current);
                ClearOriginal();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("Restore failed: " + ex);
                throw;
            }
        }

        private static void ApplyRestoreNative(OriginalConfig original, int index, bool sameNetwork, bool restoreIpv6)
        {
            string targetGateway = !string.IsNullOrEmpty(original.TargetGateway) ? original.TargetGateway : GetConfigGatewayIp();
            string targetGatewayIpv6 = original.TargetGatewayIpv6 ?? string.Empty;
            List<SavedRouteRecord> savedRoutes = ParseSavedRoutes(original);
            if (original.ExcludeTargetRoutes && !savedRoutes.Exists(r => r.DestinationPrefix == "0.0.0.0/0"))
            {
                throw new InvalidOperationException("备份只有旁路由网关，无法确定原网关；已停止恢复并保留备份。");
            }

            List<string> cleanDns4 = original.DnsServers.FindAll(d => !d.Contains(":"));
            List<string> cleanDns6 = original.DnsServers.FindAll(d => d.Contains(":"));
            bool useDhcpV4 = original.IsDnsDhcp || cleanDns4.Count == 0;
            bool useDhcpV6 = original.IsIpv6DnsDhcp || cleanDns6.Count == 0;

            SetDnsServersNative(index, false, useDhcpV4 ? null : cleanDns4);
            if (restoreIpv6)
            {
                SetDnsServersNative(index, true, useDhcpV6 ? null : cleanDns6);
            }

            RemoveTargetRoutesNative(index, "0.0.0.0/0", AddressFamily.InterNetwork, targetGateway);
            if (!string.IsNullOrEmpty(targetGatewayIpv6))
            {
                RemoveTargetRoutesNative(index, "::/0", AddressFamily.InterNetworkV6, targetGatewayIpv6);
            }

            if (sameNetwork)
            {
                RestoreRoutesNative(original, index, savedRoutes);
            }

            // DHCP can recreate a default route while the interface is being reset.
            RemoveTargetRoutesNative(index, "0.0.0.0/0", AddressFamily.InterNetwork, targetGateway);
            if (!string.IsNullOrEmpty(targetGatewayIpv6))
            {
                RemoveTargetRoutesNative(index, "::/0", AddressFamily.InterNetworkV6, targetGatewayIpv6);
            }

            NativeNetwork.FlushDnsCache();
        }

        private static void RemoveTargetRoutesNative(int interfaceIndex, string prefix, AddressFamily family, string targetGateway)
        {
            string targetNorm = NormalizeAddressText(targetGateway);
            if (string.IsNullOrEmpty(targetNorm)) return;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                bool found = false;
                foreach (RouteEntry route in NativeNetwork.GetDefaultRoutes(interfaceIndex, family))
                {
                    if (AddressesEqual(route.NextHop, targetNorm))
                    {
                        found = true;
                        NativeNetwork.DeleteRoute(route);
                    }
                }
                if (!found) break;
                Thread.Sleep(100);
            }

            List<RouteEntry> remaining = NativeNetwork.GetDefaultRoutes(interfaceIndex, family)
                .FindAll(r => AddressesEqual(r.NextHop, targetNorm));
            if (remaining.Count > 0)
            {
                List<string> hops = new List<string>();
                foreach (RouteEntry r in remaining) hops.Add(r.NextHop);
                throw new InvalidOperationException("无法删除目标默认路由 " + prefix + ": " + string.Join(", ", hops.ToArray()));
            }
        }

        private static void SaveOriginal(WifiConfig config, string targetGateway, string targetGatewayIpv6)
        {
            if (OriginalExists())
            {
                throw new InvalidOperationException("已有待恢复的配置，不能覆盖备份。");
            }

            string routesJson = CaptureRoutesJsonNative(config.InterfaceIndex, targetGatewayIpv6);
            EnsureNetworkUnchanged(config);

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath + "\\Original"))
            {
                key.SetValue("InterfaceAlias", config.InterfaceAlias ?? string.Empty, RegistryValueKind.String);
                key.SetValue("InterfaceId", config.InterfaceId ?? string.Empty, RegistryValueKind.String);
                key.SetValue("InterfaceIndex", config.InterfaceIndex, RegistryValueKind.DWord);
                key.SetValue("Gateway", config.Gateway ?? string.Empty, RegistryValueKind.String);
                key.SetValue("GatewayIpv6", string.Join(";", config.Ipv6Gateways.ToArray()), RegistryValueKind.String);
                key.SetValue("DnsServers", string.Join(";", config.DnsServers.ToArray()), RegistryValueKind.String);
                key.SetValue("IsDnsDhcp", config.IsDnsDhcp ? 1 : 0, RegistryValueKind.DWord);
                key.SetValue("IsIpv6DnsDhcp", config.IsIpv6DnsDhcp ? 1 : 0, RegistryValueKind.DWord);
                key.SetValue("IsWifi", config.IsWifi ? 1 : 0, RegistryValueKind.DWord);
                key.SetValue("Ssid", config.Ssid ?? string.Empty, RegistryValueKind.String);
                key.SetValue("NetworkAddress", config.NetworkAddress ?? string.Empty, RegistryValueKind.String);
                key.SetValue("TargetGateway", targetGateway, RegistryValueKind.String);
                key.SetValue("TargetGatewayIpv6", targetGatewayIpv6 ?? string.Empty, RegistryValueKind.String);
                key.SetValue("RoutesJson", routesJson, RegistryValueKind.String);
                key.SetValue("BackupVersion", 2, RegistryValueKind.DWord);
            }
        }

        private static string CaptureRoutesJsonNative(int interfaceIndex, string targetGatewayIpv6)
        {
            bool includeV6 = !string.IsNullOrEmpty(targetGatewayIpv6);
            List<RouteEntry> routes = NativeNetwork.GetDefaultRoutes(interfaceIndex);
            List<SavedRouteRecord> captured = new List<SavedRouteRecord>();
            bool hasV4 = false;
            foreach (RouteEntry route in routes)
            {
                if (route.DestinationPrefix == "0.0.0.0/0")
                {
                    hasV4 = true;
                }
                else if (!includeV6 || route.DestinationPrefix != "::/0")
                {
                    continue;
                }
                captured.Add(new SavedRouteRecord
                {
                    PolicyStore = route.PolicyStore,
                    DestinationPrefix = route.DestinationPrefix,
                    NextHop = route.NextHop,
                    RouteMetric = (int)route.Metric
                });
            }

            if (!hasV4)
            {
                throw new InvalidOperationException("没有可备份的 IPv4 默认路由。");
            }

            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(List<SavedRouteRecord>));
            using (MemoryStream stream = new MemoryStream())
            {
                serializer.WriteObject(stream, captured);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static bool OriginalExists()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath + "\\Original", false))
            {
                if (key == null)
                {
                    return false;
                }

                return Convert.ToInt32(key.GetValue("InterfaceIndex", 0)) > 0;
            }
        }

        private static OriginalConfig LoadOriginal()
        {
            OriginalConfig config = new OriginalConfig();
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath + "\\Original", false))
            {
                if (key == null)
                {
                    return config;
                }

                config.InterfaceIndex = Convert.ToInt32(key.GetValue("InterfaceIndex", 0));
                config.InterfaceAlias = Convert.ToString(key.GetValue("InterfaceAlias", string.Empty));
                config.InterfaceId = Convert.ToString(key.GetValue("InterfaceId", string.Empty));
                config.Gateway = Convert.ToString(key.GetValue("Gateway", string.Empty));
                string gatewayIpv6 = Convert.ToString(key.GetValue("GatewayIpv6", string.Empty));
                if (!string.IsNullOrEmpty(gatewayIpv6))
                {
                    foreach (string item in gatewayIpv6.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string norm = NormalizeAddressText(item);
                        if (!string.IsNullOrEmpty(norm) && !config.Ipv6Gateways.Contains(norm))
                        {
                            config.Ipv6Gateways.Add(norm);
                        }
                    }
                }
                string dns = Convert.ToString(key.GetValue("DnsServers", string.Empty));
                if (!string.IsNullOrEmpty(dns))
                {
                    foreach (string item in dns.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string norm = NormalizeAddressText(item);
                        if (!string.IsNullOrEmpty(norm) && !config.DnsServers.Contains(norm))
                        {
                            config.DnsServers.Add(norm);
                        }
                    }
                }
                config.IsDnsDhcp = Convert.ToInt32(key.GetValue("IsDnsDhcp", 0)) == 1;
                config.IsIpv6DnsDhcp = Convert.ToInt32(key.GetValue("IsIpv6DnsDhcp", 0)) == 1;
                config.IsWifi = Convert.ToInt32(key.GetValue("IsWifi", 0)) == 1;
                config.Ssid = Convert.ToString(key.GetValue("Ssid", string.Empty));
                config.NetworkAddress = Convert.ToString(key.GetValue("NetworkAddress", string.Empty));
                config.TargetGateway = Convert.ToString(key.GetValue("TargetGateway", string.Empty));
                config.TargetGatewayIpv6 = Convert.ToString(key.GetValue("TargetGatewayIpv6", string.Empty));
                config.RoutesJson = Convert.ToString(key.GetValue("RoutesJson", string.Empty));
                config.BackupVersion = Convert.ToInt32(key.GetValue("BackupVersion", 0));

                if (config.BackupVersion < 2)
                {
                    if (string.IsNullOrEmpty(config.TargetGateway))
                    {
                        config.TargetGateway = GetConfigGatewayIp();
                    }
                    if (string.IsNullOrEmpty(config.TargetGatewayIpv6))
                    {
                        config.TargetGatewayIpv6 = GetNormalizedConfigGatewayIpv6();
                    }
                    if (string.IsNullOrEmpty(config.Ssid))
                    {
                        config.Ssid = GetConfigSsid();
                    }
                }
            }
            NormalizeBackup(config);
            return config;
        }

        private static void NormalizeBackup(OriginalConfig config)
        {
            config.ExcludeTargetRoutes = !string.IsNullOrEmpty(config.TargetGateway) &&
                AddressesEqual(config.Gateway, config.TargetGateway);

            string target4 = NormalizeAddressText(config.TargetGateway);
            string target6 = NormalizeAddressText(config.TargetGatewayIpv6);
            // Older backups may have captured the bypass gateway as their own DNS.
            config.DnsServers.RemoveAll(d => AddressesEqual(d, target4) || AddressesEqual(d, target6));
            if (!config.DnsServers.Exists(d => !d.Contains(":"))) config.IsDnsDhcp = true;
            if (!config.DnsServers.Exists(d => d.Contains(":"))) config.IsIpv6DnsDhcp = true;
        }

        private static List<SavedRouteRecord> ParseSavedRoutes(OriginalConfig original)
        {
            List<SavedRouteRecord> result = new List<SavedRouteRecord>();
            if (string.IsNullOrWhiteSpace(original.RoutesJson)) return result;

            string json = original.RoutesJson.Trim();
            if (json.StartsWith("{"))
            {
                // PowerShell ConvertTo-Json emits a single object instead of an array when count == 1.
                json = "[" + json + "]";
            }

            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(List<SavedRouteRecord>));
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                List<SavedRouteRecord> parsed = serializer.ReadObject(stream) as List<SavedRouteRecord>;
                if (parsed != null)
                {
                    string target4 = NormalizeAddressText(original.TargetGateway);
                    string target6 = NormalizeAddressText(original.TargetGatewayIpv6);
                    foreach (SavedRouteRecord item in parsed)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.DestinationPrefix) || string.IsNullOrWhiteSpace(item.NextHop))
                            continue;
                        string normHop = NormalizeAddressText(item.NextHop);
                        bool isTarget4 = item.DestinationPrefix == "0.0.0.0/0" && !string.IsNullOrEmpty(target4) && normHop == target4;
                        bool isTarget6 = item.DestinationPrefix == "::/0" && !string.IsNullOrEmpty(target6) && normHop == target6;
                        if (!isTarget4 && !isTarget6)
                        {
                            result.Add(item);
                        }
                    }
                }
            }
            return result;
        }

        private static bool IsSameNetwork(OriginalConfig original, WifiConfig current)
        {
            if (current == null || !current.IsConnected) return false;

            bool idMatch = !string.IsNullOrEmpty(original.InterfaceId) &&
                string.Equals(original.InterfaceId, current.InterfaceId, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(original.InterfaceId) && !string.IsNullOrEmpty(original.InterfaceAlias))
            {
                idMatch = string.Equals(original.InterfaceAlias, current.InterfaceAlias, StringComparison.OrdinalIgnoreCase);
            }
            if (!idMatch) return false;

            if (original.BackupVersion >= 2)
            {
                return !string.IsNullOrEmpty(original.NetworkAddress) &&
                    original.NetworkAddress == current.NetworkAddress && original.IsWifi == current.IsWifi &&
                    (!original.IsWifi || (!string.IsNullOrEmpty(original.Ssid) && original.Ssid == current.Ssid));
            }

            if (current.IsWifi)
            {
                string expectedSsid = !string.IsNullOrEmpty(original.Ssid) ? original.Ssid : GetConfigSsid();
                if (!string.IsNullOrEmpty(expectedSsid) && !string.IsNullOrEmpty(current.Ssid))
                {
                    return string.Equals(expectedSsid, current.Ssid, StringComparison.Ordinal);
                }
            }
            return true;
        }

        private static void EnsureNetworkUnchanged(WifiConfig expected)
        {
            string wifiInterfaceId;
            string ssid = GetActiveWifiSsid(out wifiInterfaceId);
            WifiConfig current = GetCurrentNetworkConfig(ssid, wifiInterfaceId, expected.InterfaceId);
            if (current == null || !string.Equals(expected.InterfaceId, current.InterfaceId, StringComparison.OrdinalIgnoreCase) ||
                expected.IsConnected != current.IsConnected ||
                expected.NetworkAddress != current.NetworkAddress || expected.IsWifi != current.IsWifi ||
                (expected.IsWifi && !string.IsNullOrEmpty(expected.Ssid) && (string.IsNullOrEmpty(current.Ssid) || !string.Equals(expected.Ssid, current.Ssid, StringComparison.Ordinal))))
                throw new InvalidOperationException("操作期间网络已变化，已停止处理并保留备份。");
        }

        private static void RestoreRoutesNative(OriginalConfig original, int index, List<SavedRouteRecord> savedRoutes)
        {
            if (savedRoutes != null && savedRoutes.Count > 0)
            {
                foreach (SavedRouteRecord saved in savedRoutes)
                {
                    string next = NormalizeAddressText(saved.NextHop);
                    if (string.IsNullOrEmpty(next)) continue;
                    NativeNetwork.CreateOrSetDefaultRoute(index, saved.DestinationPrefix, next, (uint)Math.Max(0, saved.RouteMetric));
                }
                return;
            }

            if (!string.IsNullOrEmpty(original.Gateway))
            {
                try { NativeNetwork.CreateOrSetDefaultRoute(index, "0.0.0.0/0", original.Gateway, 10); } catch { }
            }
            foreach (string old in original.Ipv6Gateways)
            {
                if (string.IsNullOrWhiteSpace(old)) continue;
                try { NativeNetwork.CreateOrSetDefaultRoute(index, "::/0", old, 10); } catch { }
            }
        }

        private static void VerifyRestored(OriginalConfig original, int index, bool sameNetwork, bool restoreIpv6)
        {
            VerifyRoutesRestoredNative(original, index, sameNetwork);
            VerifyDnsRestored(original, index, false);
            if (restoreIpv6) VerifyDnsRestored(original, index, true);
        }

        private static void VerifyRoutesRestoredNative(OriginalConfig original, int index, bool sameNetwork)
        {
            string target4 = !string.IsNullOrEmpty(original.TargetGateway) ? original.TargetGateway : GetConfigGatewayIp();
            string target6 = original.TargetGatewayIpv6 ?? string.Empty;
            List<RouteEntry> routes = NativeNetwork.GetDefaultRoutes(index);
            List<SavedRouteRecord> savedRoutes = ParseSavedRoutes(original);

            foreach (RouteEntry route in routes)
            {
                bool owned = (route.DestinationPrefix == "0.0.0.0/0" && AddressesEqual(route.NextHop, target4)) ||
                    (!string.IsNullOrEmpty(target6) && route.DestinationPrefix == "::/0" && AddressesEqual(route.NextHop, target6));
                bool wasOriginal = sameNetwork && savedRoutes.Exists(s =>
                    s.DestinationPrefix == route.DestinationPrefix && AddressesEqual(s.NextHop, route.NextHop));
                if (owned && !wasOriginal)
                {
                    throw new InvalidOperationException("目标旁路由仍有残留路由，备份已保留。");
                }
            }

            if (sameNetwork)
            {
                if (savedRoutes.Count > 0)
                {
                    foreach (SavedRouteRecord saved in savedRoutes)
                    {
                        bool matched = routes.Exists(r =>
                            r.DestinationPrefix == saved.DestinationPrefix &&
                            AddressesEqual(r.NextHop, saved.NextHop) &&
                            r.Metric == (uint)Math.Max(0, saved.RouteMetric));
                        if (!matched)
                        {
                            throw new InvalidOperationException("原始路由恢复校验失败，备份已保留。");
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(original.Gateway))
                {
                    if (!routes.Exists(r => r.DestinationPrefix == "0.0.0.0/0" && AddressesEqual(r.NextHop, original.Gateway)))
                    {
                        throw new InvalidOperationException("原始默认网关未恢复，备份已保留。");
                    }
                }
            }
        }

        private static void VerifyDnsRestored(OriginalConfig original, int index, bool ipv6)
        {
            string registryFamily = ipv6 ? "Tcpip6" : "Tcpip";
            List<string> cleanDns = original.DnsServers.FindAll(d => d.Contains(":") == ipv6);
            bool dhcp = ipv6 ? (original.IsIpv6DnsDhcp || cleanDns.Count == 0) : (original.IsDnsDhcp || cleanDns.Count == 0);
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + registryFamily + @"\Parameters\Interfaces\" + original.InterfaceId))
            {
                if (key == null) throw new InvalidOperationException("无法校验 DNS 配置，备份已保留。");
                string nameServer = key.GetValue("NameServer") as string;
                bool actualDhcp = string.IsNullOrWhiteSpace(nameServer);
                if (dhcp && !actualDhcp) throw new InvalidOperationException("DNS 获取方式恢复失败（未能重置为 DHCP），备份已保留。");
                if (!dhcp && actualDhcp) throw new InvalidOperationException("DNS 获取方式恢复失败（未写入静态 DNS），备份已保留。");
            }
            if (dhcp) return;

            List<string> actual = GetInterfaceDnsAddresses(index, ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);
            List<string> expected = new List<string>();
            foreach (string addr in cleanDns)
            {
                string norm = NormalizeAddressText(addr);
                if (!string.IsNullOrEmpty(norm)) expected.Add(norm);
            }
            if (string.Join(",", expected.ToArray()) != string.Join(",", actual.ToArray()))
            {
                throw new InvalidOperationException("静态 DNS 恢复校验失败，备份已保留。");
            }
        }

        private static void ClearOriginal()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath, true))
            {
                if (key != null)
                {
                    key.DeleteSubKeyTree("Original", false);
                }
            }
        }

        private static string GetNormalizedConfigGatewayIpv6()
        {
            return GetNormalizedConfigGatewayIpv6(false);
        }

        private static string GetNormalizedConfigGatewayIpv6(bool throwOnInvalid)
        {
            string raw = GetConfigGatewayIpv6();
            string normalized;
            string error;
            if (TryNormalizeGatewayIpv6Input(raw, out normalized, out error))
            {
                return normalized;
            }

            if (throwOnInvalid)
            {
                throw new InvalidOperationException(error);
            }

            return string.Empty;
        }

        private static bool ContainsAddress(IEnumerable<string> addresses, string target)
        {
            string normalizedTarget = NormalizeAddressText(target);
            if (string.IsNullOrEmpty(normalizedTarget))
            {
                return false;
            }

            foreach (string address in addresses)
            {
                if (NormalizeAddressText(address) == normalizedTarget)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AddressesEqual(string left, string right)
        {
            string normalizedLeft = NormalizeAddressText(left);
            string normalizedRight = NormalizeAddressText(right);
            return normalizedLeft.Length > 0 && normalizedLeft == normalizedRight;
        }

        private static string NormalizeAddressText(string value)
        {
            string candidate = (value ?? string.Empty).Trim();
            if (candidate.Length == 0)
            {
                return string.Empty;
            }

            if (candidate.StartsWith("[") && candidate.Contains("]"))
            {
                int endBracket = candidate.IndexOf(']');
                candidate = candidate.Substring(1, endBracket - 1).Trim();
            }

            int slashIndex = candidate.IndexOf('/');
            if (slashIndex >= 0)
            {
                candidate = candidate.Substring(0, slashIndex).Trim();
            }

            int zoneIndex = candidate.IndexOf('%');
            if (zoneIndex >= 0)
            {
                candidate = candidate.Substring(0, zoneIndex).Trim();
            }

            IPAddress address;
            if (IPAddress.TryParse(candidate, out address))
            {
                return address.ToString().ToLowerInvariant();
            }

            return candidate.ToLowerInvariant();
        }

        private static void SetDnsServersNative(int interfaceIndex, bool ipv6, List<string> servers)
        {
            string family = ipv6 ? "ipv6" : "ipv4";
            List<string> clean = new List<string>();
            if (servers != null)
            {
                foreach (string s in servers)
                {
                    string norm = NormalizeAddressText(s);
                    if (!string.IsNullOrEmpty(norm) && !clean.Contains(norm))
                    {
                        clean.Add(norm);
                    }
                }
            }

            if (clean.Count == 0)
            {
                RunCommand("netsh.exe", string.Format("interface {0} set dnsservers name={1} source=dhcp", family, interfaceIndex), 10000);
                return;
            }

            RunCommand("netsh.exe", string.Format("interface {0} set dnsservers name={1} source=static address={2} validate=no",
                family, interfaceIndex, QuoteWindowsCommandLineArgument(clean[0])), 10000);

            for (int i = 1; i < clean.Count; i++)
            {
                RunCommand("netsh.exe", string.Format("interface {0} add dnsservers name={1} address={2} index={3} validate=no",
                    family, interfaceIndex, QuoteWindowsCommandLineArgument(clean[i]), i + 1), 10000);
            }
        }

        private static List<string> GetInterfaceDnsAddresses(int interfaceIndex, AddressFamily? filterFamily = null)
        {
            List<string> result = new List<string>();
            foreach (NetworkInterface item in NetworkInterface.GetAllNetworkInterfaces())
            {
                IPInterfaceProperties props = item.GetIPProperties();
                IPv4InterfaceProperties v4 = props.GetIPv4Properties();
                int idx = v4 != null ? v4.Index : 0;
                if (idx != interfaceIndex && filterFamily == AddressFamily.InterNetworkV6)
                {
                    IPv6InterfaceProperties v6 = null;
                    try { v6 = props.GetIPv6Properties(); } catch { }
                    if (v6 != null) idx = v6.Index;
                }
                if (idx != interfaceIndex) continue;

                foreach (IPAddress dns in props.DnsAddresses)
                {
                    if (filterFamily.HasValue && dns.AddressFamily != filterFamily.Value) continue;
                    if (dns.AddressFamily != AddressFamily.InterNetwork && dns.AddressFamily != AddressFamily.InterNetworkV6) continue;
                    string norm = NormalizeAddressText(dns.ToString());
                    if (!string.IsNullOrEmpty(norm) && !result.Contains(norm))
                    {
                        result.Add(norm);
                    }
                }
                break;
            }
            return result;
        }

        private static void VerifyApplied(int interfaceIndex, string targetGateway, string targetGatewayIpv6)
        {
            List<RouteEntry> routes = NativeNetwork.GetDefaultRoutes(interfaceIndex);
            List<string> dns = GetInterfaceDnsAddresses(interfaceIndex);

            VerifyAppliedFamily(routes, dns, "0.0.0.0/0", AddressFamily.InterNetwork, targetGateway, "IPv4");
            if (!string.IsNullOrEmpty(targetGatewayIpv6))
            {
                VerifyAppliedFamily(routes, dns, "::/0", AddressFamily.InterNetworkV6, targetGatewayIpv6, "IPv6");
            }
        }

        private static void VerifyAppliedFamily(List<RouteEntry> routes, List<string> dns, string prefix, AddressFamily family, string target, string label)
        {
            string targetNorm = NormalizeAddressText(target);
            RouteEntry targetRoute = routes.Find(r => r.Family == family && AddressesEqual(r.NextHop, targetNorm));
            if (targetRoute == null)
            {
                throw new InvalidOperationException(label + " 默认网关未切换到目标地址。");
            }

            // Only fail if another gateway has equal or higher priority (metric <= targetRoute.Metric).
            // Low-priority RA routes (e.g. metric 4096) do not preempt our metric 0 target route.
            List<string> unexpected = new List<string>();
            foreach (RouteEntry route in routes)
            {
                if (route.Family == family && !AddressesEqual(route.NextHop, targetNorm) && route.Metric <= targetRoute.Metric)
                {
                    unexpected.Add(route.NextHop);
                }
            }
            if (unexpected.Count > 0)
            {
                throw new InvalidOperationException(label + " 默认路由仍存在其他网关: " + string.Join(", ", unexpected.ToArray()));
            }

            if (!ContainsAddress(dns, targetNorm))
            {
                throw new InvalidOperationException("DNS 未包含目标 " + label + " 地址。");
            }
        }

        private static bool HasDefaultRoute(int interfaceIndex, string destinationPrefix, string nextHop)
        {
            if (interfaceIndex <= 0 || string.IsNullOrWhiteSpace(destinationPrefix) || string.IsNullOrWhiteSpace(nextHop))
            {
                return false;
            }

            AddressFamily family = destinationPrefix == "::/0" ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            string targetNorm = NormalizeAddressText(nextHop);
            List<RouteEntry> routes = NativeNetwork.GetDefaultRoutes(interfaceIndex, family);
            return routes.Exists(r => AddressesEqual(r.NextHop, targetNorm));
        }

        private static bool HasCompetingDefaultRoute(string targetGateway, WifiConfig current, string targetGatewayIpv6)
        {
            if (current == null || current.InterfaceIndex <= 0) return false;
            List<RouteEntry> routes = NativeNetwork.GetDefaultRoutes(current.InterfaceIndex);
            return HasCompetingDefaultRoute(routes, targetGateway, targetGatewayIpv6);
        }

        internal static bool HasCompetingDefaultRoute(List<RouteEntry> routes, string targetGateway, string targetGatewayIpv6)
        {
            if (IsFamilyDrifted(routes, AddressFamily.InterNetwork, targetGateway)) return true;
            if (!string.IsNullOrEmpty(targetGatewayIpv6) && IsFamilyDrifted(routes, AddressFamily.InterNetworkV6, targetGatewayIpv6)) return true;
            return false;
        }

        internal static bool IsBypassInControl(List<RouteEntry> routes, string targetGateway)
        {
            return !IsFamilyDrifted(routes, AddressFamily.InterNetwork, targetGateway);
        }

        private static bool IsFamilyDrifted(List<RouteEntry> routes, AddressFamily family, string target)
        {
            string targetNorm = NormalizeAddressText(target);
            RouteEntry targetRoute = routes.Find(r => r.Family == family && AddressesEqual(r.NextHop, targetNorm));
            if (targetRoute == null) return true;
            if (targetRoute.Metric != 0) return true;

            foreach (RouteEntry route in routes)
            {
                if (route.Family == family && !AddressesEqual(route.NextHop, targetNorm) && route.Metric <= targetRoute.Metric)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool CheckHealth(string targetGateway)
        {
            OriginalConfig original = LoadOriginal();
            WifiConfig current = RequireManagedNetwork(original, targetGateway);
            IPAddress source = IPAddress.Parse(current.IPv4Address);
            bool reachable = ProbeDns(source, targetGateway) ||
                ProbeTcp(source, "1.1.1.1", 443) || ProbeTcp(source, "8.8.8.8", 443);
            EnsureNetworkUnchanged(current);
            if (HasCompetingDefaultRoute(original.TargetGateway, current, original.TargetGatewayIpv6))
                throw new InvalidOperationException("检查期间默认路由变化，本轮健康检查已忽略。");
            return reachable;
        }

        private static bool ProbeDns(IPAddress source, string targetGateway)
        {
            byte[] identifier = Guid.NewGuid().ToByteArray();
            List<byte> request = new List<byte> { identifier[0], identifier[1], 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            string name = Guid.NewGuid().ToString("N") + ".example.com";
            foreach (string label in name.Split('.'))
            {
                request.Add((byte)label.Length);
                request.AddRange(Encoding.ASCII.GetBytes(label));
            }
            request.AddRange(new byte[] { 0, 0, 1, 0, 1 });
            byte[] query = request.ToArray();
            try
            {
                using (UdpClient client = new UdpClient(new IPEndPoint(source, 0)))
                {
                    client.Client.ReceiveTimeout = 1500;
                    client.Client.SendTimeout = 1500;
                    client.Connect(IPAddress.Parse(targetGateway), 53);
                    client.Send(query, query.Length);
                    IPEndPoint remote = null;
                    byte[] reply = client.Receive(ref remote);
                    return IsHealthyDnsReply(query, reply);
                }
            }
            catch (SocketException) { return false; }
        }

        private static bool IsHealthyDnsReply(byte[] query, byte[] reply)
        {
            if (reply == null || reply.Length < query.Length || reply[0] != query[0] || reply[1] != query[1] ||
                (reply[2] & 0xFA) != 0x80 || reply[4] != 0 || reply[5] != 1) return false;
            for (int position = 12; position < query.Length; position++)
                if (reply[position] != query[position]) return false;
            int responseCode = reply[3] & 15;
            return responseCode == 3 || (responseCode == 0 && (reply[6] != 0 || reply[7] != 0));
        }

        private static bool ProbeTcp(IPAddress source, string host, int port)
        {
            try
            {
                using (TcpClient client = new TcpClient(new IPEndPoint(source, 0)))
                {
                    IAsyncResult result = client.BeginConnect(IPAddress.Parse(host), port, null, null);
                    using (WaitHandle handle = result.AsyncWaitHandle)
                    {
                        if (!handle.WaitOne(1500)) return false;
                    }
                    client.EndConnect(result);
                    return client.Connected;
                }
            }
            catch (SocketException) { return false; }
        }

        private static string QuoteWindowsCommandLineArgument(string value)
        {
            StringBuilder argument = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char character in value ?? string.Empty)
            {
                if (character == '\\') { backslashes++; continue; }
                argument.Append('\\', character == '"' ? backslashes * 2 + 1 : backslashes);
                argument.Append(character);
                backslashes = 0;
            }
            argument.Append('\\', backslashes * 2);
            return argument.Append('"').ToString();
        }

        private static string RunCommand(string fileName, string arguments, int timeoutMilliseconds)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            CommandJob job = null;
            try
            {
                try { job = new CommandJob(); }
                catch (Exception ex) { DiagnosticLog.Write("CommandJob unavailable, falling back: " + ex.Message); }

                using (Process process = Process.Start(psi))
                {
                    if (job != null)
                    {
                        try { job.Assign(process); }
                        catch (Exception ex)
                        {
                            DiagnosticLog.Write("CommandJob assign failed, continuing without job object: " + ex.Message);
                            job.Dispose();
                            job = null;
                        }
                    }

                    Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                    Task<string> errorTask = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(timeoutMilliseconds))
                    {
                        StopProcessTree(process, job);
                        throw new TimeoutException(fileName + " 执行超时，已停止命令；请检查网络状态。");
                    }
                    if (!Task.WaitAll(new Task[] { outputTask, errorTask }, 2000))
                    {
                        StopProcessTree(process, job);
                        throw new TimeoutException(fileName + " 输出读取超时。");
                    }
                    string output = outputTask.Result;
                    string error = errorTask.Result;
                    if (process.ExitCode != 0)
                    {
                        throw new InvalidOperationException(CleanCommandError(error, output));
                    }
                    return output;
                }
            }
            finally
            {
                if (job != null) job.Dispose();
            }
        }

        private static string CleanCommandError(string error, string output)
        {
            string text = string.IsNullOrWhiteSpace(error) ? output : error;
            if (string.IsNullOrWhiteSpace(text))
            {
                return "命令执行失败。";
            }

            text = text.Trim();
            return string.IsNullOrWhiteSpace(text) ? "命令执行失败。" : text;
        }

        private static void StopProcessTree(Process process, CommandJob job)
        {
            if (job != null)
            {
                job.Terminate();
            }
            else
            {
                try { if (!process.HasExited) process.Kill(); } catch { }
            }
            if (!process.WaitForExit(3000)) throw new TimeoutException("无法确认命令已停止，请勿继续切换网络。");
        }

        [DataContract]
        private sealed class SavedRouteRecord
        {
            [DataMember]
            public string PolicyStore;
            [DataMember]
            public string DestinationPrefix;
            [DataMember]
            public string NextHop;
            [DataMember]
            public int RouteMetric;
        }

        private sealed class OriginalConfig
        {
            public bool ExcludeTargetRoutes;
            public int BackupVersion;
            public string RoutesJson;
            public string TargetGateway;
            public string TargetGatewayIpv6;
            public string Ssid;
            public string NetworkAddress;
            public bool IsWifi;
            public bool IsIpv6DnsDhcp;
            public string InterfaceAlias;
            public string InterfaceId;
            public int InterfaceIndex;
            public string Gateway;
            public List<string> Ipv6Gateways = new List<string>();
            public List<string> DnsServers = new List<string>();
            public bool IsDnsDhcp;
        }
    }

    internal sealed class CommandJob : IDisposable
    {
        private readonly Microsoft.Win32.SafeHandles.SafeFileHandle handle;

        public CommandJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            ExtendedLimitInformation limits = new ExtendedLimitInformation();
            limits.BasicLimitInformation.LimitFlags = 0x2000;
            if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimitInformation))))
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new System.ComponentModel.Win32Exception(error);
            }
        }

        public void Assign(Process process)
        {
            if (AssignProcessToJobObject(handle, process.Handle)) return;
            int error = Marshal.GetLastWin32Error();
            if (process.HasExited) return;
            process.Kill();
            process.WaitForExit(3000);
            throw new System.ComponentModel.Win32Exception(error, "无法监控命令进程，已停止执行。");
        }

        public void Terminate()
        {
            if (!TerminateJobObject(handle, 1)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Dispose()
        {
            handle.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimitInformation
        {
            public BasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(Microsoft.Win32.SafeHandles.SafeFileHandle job, int informationClass, ref ExtendedLimitInformation information, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(Microsoft.Win32.SafeHandles.SafeFileHandle job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(Microsoft.Win32.SafeHandles.SafeFileHandle job, uint exitCode);
    }

    internal sealed class LatencyResult
    {
        public bool Success;
        public long ElapsedMilliseconds;
        public bool TimedOut;
        public string ErrorMessage;
    }

    internal static class ChatGptLatencyTester
    {
        private const string TargetHost = "chatgpt.com";
        private const int TargetPort = 443;
        private const int TimeoutMs = 6000;

        public static LatencyResult Test()
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                using (System.Net.Sockets.TcpClient client = new System.Net.Sockets.TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect(TargetHost, TargetPort, null, null);
                    bool completed;
                    using (WaitHandle waitHandle = ar.AsyncWaitHandle)
                    {
                        completed = waitHandle.WaitOne(TimeoutMs);
                    }
                    stopwatch.Stop();

                    if (!completed || !client.Connected)
                    {
                        try { client.Close(); } catch { }
                        return new LatencyResult
                        {
                            Success = false,
                            ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                            TimedOut = true,
                            ErrorMessage = "连接超时。"
                        };
                    }

                    client.EndConnect(ar);
                    return new LatencyResult
                    {
                        Success = true,
                        ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                        TimedOut = false,
                        ErrorMessage = string.Empty
                    };
                }
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                return new LatencyResult
                {
                    Success = false,
                    ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                    TimedOut = stopwatch.ElapsedMilliseconds >= TimeoutMs,
                    ErrorMessage = ShortenError(ex.Message)
                };
            }
        }

        private static string ShortenError(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return "连接失败。";
            }

            return message.Length > 34 ? message.Substring(0, 34) + "..." : message;
        }
    }
}
