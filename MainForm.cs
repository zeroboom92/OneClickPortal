using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace BrowserThumbnailPrototype;

public sealed partial class MainForm : Form
{
    private TopDockController? _topDock;
    private PortalBackgroundController? _background;
    private const int WidgetWidth = 832;
    private const int WidgetHeight = 40;
    private const int FloatingWidgetWidth = 590;
    private const int FloatingWidgetHeight = 66;
    private PortalDisplayMode _displayMode = AppPreferences.GetDisplayMode();
    private bool _changingDisplayMode = true;
    private readonly bool _closeToTray;

    private readonly TableLayoutPanel _rootLayout = new();
    private readonly TableLayoutPanel _connectionControls = new();
    private readonly Panel _separator = CreateSeparator();
    private readonly Label _brandLabel = new PortalTextLabel();
    private readonly Label _statusLabel = new PortalTextLabel();
    private Image? _brandIcon;
    private readonly ComboBox _browserWindows = new();
    private readonly ToolTip _statusTip = new() { AutoPopDelay = 15000 };
    private readonly TableLayoutPanel _topTaskButtonPanel = new();
    private readonly TableLayoutPanel _bottomTaskButtonPanel = new();
    private readonly TableLayoutPanel _overviewTaskButtonPanel = new();
    private readonly NotifyIcon _trayIcon = new();
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly ToolStripMenuItem _dockMenuItem = new("상단 숨김 · 슬라이드");
    private bool _exitRequested;
    private readonly Button _refreshButton = new();
    private readonly Button _launchBrowserButton = new();
    private readonly Button _connectButton = new();
    private readonly Button _settingsButton = new();
    private readonly Button _closeButton = new();
    private readonly List<Button> _taskButtons = new();
    private readonly System.Windows.Forms.Timer _healthTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _portalSessionTimer = new() { Interval = 60 * 1000 };
    private readonly SemaphoreSlim _portalOperationGate = new(1, 1);
    private readonly SystemSleepGuard _systemSleepGuard = new();
    private readonly HashSet<string> _notifiedExpiredSystems = new(StringComparer.Ordinal);
    private readonly HashSet<string> _notifiedRecoverySystems = new(StringComparer.Ordinal);
    private readonly HashSet<string> _confirmedExpiredSystems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastSessionSuccessAt = new(StringComparer.Ordinal);

    private IntPtr _sourceWindow;
    private bool _workflowRunning;
    private bool _portalSessionCheckRunning;
    private bool _applyingWindowShape;
    private bool _isClosing;
    private string? _connectedProcessName;
    private int? _devToolsPort;
    private string? _connectedEducationOfficeCode;
    private CancellationTokenSource? _workflowCancellationSource;
    private CancellationTokenSource? _sessionCheckCancellationSource;
    private CancellationTokenSource? _settingsEducationDataOpen;
    private int _sourceExtendedStyle;
    private bool _sourceTransparent;
    private PortalTaskKind? _pendingTaskKind;
    private string? _pendingTaskSystemName;
    private long _connectionGeneration;
    private Form? _sessionNoticeForm;
    private Label? _sessionNoticeLabel;
    private bool _sessionNoticeIsSessionStatus;
    private string? _sleepGuardFailureMessage;

    public MainForm(bool closeToTray = true, bool studentNotificationPreview = false)
        : this(closeToTray, CreateNotificationCenter(closeToTray, studentNotificationPreview), studentNotificationPreview)
    {
    }

    internal MainForm(bool closeToTray, NotificationCenter notificationCenter, bool studentNotificationPreview = false)
    {
        _closeToTray = closeToTray;
        _studentNotificationPreview = studentNotificationPreview;
        _notificationCenter = notificationCenter;
        Text = "원클릭 업무포털";
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        TopMost = AppPreferences.IsAlwaysOnTopEnabled();
        MinimumSize = new Size(WidgetWidth, WidgetHeight);
        Size = new Size(WidgetWidth, WidgetHeight);
        ShowInTaskbar = false;
        BackColor = Color.White;
        ForeColor = Color.FromArgb(34, 40, 50);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("맑은 고딕", 9F);

        BuildUi();
        InitializeApprovalBadge();
        InitializeApprovalMenu();
        ConfigureWindowLayout(_displayMode);
        InitializeTray();
        InitializeNotifications();
        // 고배율 화면에서도 고정 크기 UI가 글자와 함께 확대되도록 96 DPI를 디자인 기준으로 지정합니다.
        // 실제 컨트롤을 만든 뒤에 지정해야 창과 버튼까지 함께 자동 배율 조정됩니다.
        AutoScaleDimensions = new SizeF(96F, 96F);
        _background = new PortalBackgroundController(this, () => _displayMode == PortalDisplayMode.TopDock);
        ApplyWindowOpacity();
        AppLogger.Info("Application", "프로그램 시작");
        if (!_systemSleepGuard.TryEnable())
        {
            AppLogger.Info("Application", "자동 절전 방지를 사용할 수 없습니다.");
            _sleepGuardFailureMessage = "자동 절전 방지 요청에 실패했습니다. 로그에서 WindowsPower 오류를 확인해 주세요.";
        }

        Shown += (_, _) =>
        {
            _topDock = new TopDockController(this);
            _topDock.RegisterDragControl(_brandLabel);
            ApplyDisplayMode(_displayMode);
            RefreshBrowserWindows();
            if (_sleepGuardFailureMessage is not null)
            {
                SetStatus("자동 절전 방지 실패 · WindowsPower 로그 확인 필요");
                ShowSessionNotice("자동 절전 방지 실패", _sleepGuardFailureMessage);
            }
        };
        DpiChanged += (_, _) => KeepWindowWithinWorkingArea();
        LocationChanged += (_, _) =>
        {
            if (Visible && !_changingDisplayMode && _displayMode == PortalDisplayMode.FloatingWindow)
            {
                try
                {
                    AppPreferences.SetWindowLocation(Location);
                }
                catch (Exception exception)
                {
                    AppLogger.Error("Preferences", "프로그램 위치 저장 실패", exception);
                }
            }
        };
        FormClosed += (_, _) =>
        {
            AppLogger.Info("Application", "프로그램 종료");
            DisconnectBrowser();
        };
        FormClosing += async (_, e) =>
        {
            CloseApprovalMenu();
            if (_closeToTray && !_exitRequested && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (_topDock?.Enabled == true) _topDock.SetExpanded(false);
                else Hide();
                return;
            }

            SystemEvents.SessionSwitch -= OnWindowsSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _isClosing = true;
            CloseNotificationCenter();
            StopEducationDataApprovalMonitoring();
            if (!_educationDataCleanup.IsCompleted && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (!_waitingForEducationDataClose)
                {
                    _waitingForEducationDataClose = true;
                    await _educationDataCleanup;
                    if (!IsDisposed && !Disposing) BeginInvoke(new Action(Close));
                }
                return;
            }
            _healthTimer.Stop();
            _portalSessionTimer.Stop();
            StopApprovalMonitoring();
            StopFieldTripReportMonitoring();
            StopAbsenceReportMonitoring();
            StopNiceApprovalMonitoring();
            _workflowCancellationSource?.Cancel();
            _sessionCheckCancellationSource?.Cancel();
            _settingsEducationDataOpen?.Cancel();
            _systemSleepGuard.Dispose();
        };
        _healthTimer.Tick += (_, _) => CheckSourceWindow();
        _healthTimer.Start();
        _portalSessionTimer.Tick += async (_, _) => await CheckPortalSessionsInBackgroundAsync();
        _approvalBadgeTimer.Tick += async (_, _) => await RefreshScheduledApprovalBadgeAsync();
        _fieldTripReportTimer.Tick += async (_, _) => await RefreshScheduledFieldTripReportsAsync();
        _absenceReportTimer.Tick += async (_, _) => await RefreshScheduledAbsenceReportsAsync();
        _niceApprovalTimer.Tick += async (_, _) => await RefreshScheduledNiceApprovalsAsync();
        _educationDataTimer.Tick += async (_, _) => await RefreshEducationDataApprovalsAsync();
        SystemEvents.SessionSwitch += OnWindowsSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        if (_studentNotificationPreview) InitializeStudentNotificationPreview();
    }

    private void InitializeTray()
    {
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        _trayMenu.Items.Add("원클릭 업무포털 열기", null, (_, _) => BringWidgetToFront());
        _trayMenu.Items.Add("설정", null, (_, _) =>
        {
            BringWidgetToFront();
            OpenSettings();
        });
        _dockMenuItem.Checked = _displayMode == PortalDisplayMode.TopDock;
        _dockMenuItem.Click += (_, _) =>
        {
            var mode = _displayMode == PortalDisplayMode.TopDock
                ? PortalDisplayMode.FloatingWindow : PortalDisplayMode.TopDock;
            try
            {
                AppPreferences.SetDisplayMode(mode);
                ApplyDisplayMode(mode);
                BringWidgetToFront();
            }
            catch (Exception exception)
            {
                AppLogger.Error("Preferences", "표시 방식 변경 실패", exception);
                MessageBox.Show(this, exception.Message, "표시 방식 변경 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        _trayMenu.Items.Add(_dockMenuItem);
        _notificationMenuItem.Click += (_, _) => OpenNotificationCenter();
        _trayMenu.Items.Add(_notificationMenuItem);
        _trayMenu.Items.Add("업데이트 내용 보기", null, (_, _) => ShowUpdateAnnouncement(force: true));
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("완전히 종료", null, (_, _) =>
        {
            _exitRequested = true;
            Close();
        });
        _trayIcon.Text = "원클릭 업무포털 · 클릭하여 열기";
        _trayIcon.Icon = Icon;
        _trayIcon.ContextMenuStrip = _trayMenu;
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) BringWidgetToFront();
        };
        _trayIcon.BalloonTipClicked += (_, _) => OpenNotificationCenter();
        _trayIcon.Visible = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeApprovalMenu();
            DisposeNotifications();
            StopApprovalMonitoring();
            StopFieldTripReportMonitoring();
            StopAbsenceReportMonitoring();
            StopNiceApprovalMonitoring();
            StopEducationDataApprovalMonitoring();
            _topDock?.Dispose();
            _background?.Dispose();
            _statusTip.Dispose();
            _brandIcon?.Dispose();
            _statusLabel.Dispose();
            _trayIcon.Dispose();
            _trayMenu.Dispose();
            _healthTimer.Dispose();
            _portalSessionTimer.Dispose();
            _approvalBadgeTimer.Dispose();
            _fieldTripReportTimer.Dispose();
            _absenceReportTimer.Dispose();
            _niceApprovalTimer.Dispose();
            _educationDataTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnWindowsSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        AppLogger.Info("WindowsSession", e.Reason.ToString());
        if (e.Reason == SessionSwitchReason.SessionUnlock)
            RequestSessionCheckAfterResume();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        AppLogger.Info("WindowsPower", e.Mode.ToString());
        if (e.Mode == PowerModes.Resume)
            RequestSessionCheckAfterResume();
    }

    private void RequestSessionCheckAfterResume()
    {
        if (_isClosing || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(async () =>
            {
                if (!_isClosing && _portalSessionTimer.Enabled)
                    await CheckPortalSessionsInBackgroundAsync();
            }));
        }
        catch (InvalidOperationException) { /* Window closed during resume. */ }
    }

    private void BuildUi()
    {
        _rootLayout.Dock = DockStyle.Fill;
        _rootLayout.ColumnCount = 10;
        _rootLayout.RowCount = 1;
        _rootLayout.Padding = new Padding(8, 6, 8, 6);
        _rootLayout.BackColor = Color.White;
        foreach (var width in new[] { 30, 251, 8, 163, 3, 163, 102, 32, 32, 32 })
            _rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        _rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(_rootLayout);

        using var appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        using var smallIcon = new Icon(appIcon, new Size(24, 24));
        _brandIcon = smallIcon.ToBitmap();
        _brandLabel.Image = _brandIcon;
        _brandLabel.Text = string.Empty;
        _brandLabel.ImageAlign = ContentAlignment.MiddleCenter;
        _brandLabel.AccessibleName = "원클릭 업무포털 상태";
        _brandLabel.Margin = new Padding(0, 0, 4, 0);
        _brandLabel.Dock = DockStyle.Fill;
        _rootLayout.Controls.Add(_brandLabel, 0, 0);
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.Margin = new Padding(0);
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.AutoEllipsis = true;
        _statusLabel.ForeColor = Color.FromArgb(92, 102, 116);

        _browserWindows.DropDownStyle = ComboBoxStyle.DropDownList;
        _browserWindows.DropDownWidth = 360;
        _browserWindows.BackColor = Color.FromArgb(248, 249, 251);
        _browserWindows.ForeColor = Color.FromArgb(45, 52, 64);
        _browserWindows.AccessibleName = "브라우저 창 목록";
        var connectionControls = _connectionControls;
        connectionControls.Dock = DockStyle.Fill;
        connectionControls.ColumnCount = 4;
        connectionControls.RowCount = 1;
        connectionControls.Margin = new Padding(0);
        connectionControls.Padding = new Padding(0);
        connectionControls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        connectionControls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
        connectionControls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 61));
        connectionControls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        connectionControls.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        connectionControls.Controls.Add(_browserWindows, 0, 0);

        StyleButton(_refreshButton, "↻", 28, Color.FromArgb(241, 244, 248), Color.FromArgb(74, 84, 100));
        _refreshButton.AccessibleName = "브라우저 창 목록, 에듀파인·나이스 결재 건수, 교외체험학습 보고서 및 결석신고서 접수대기 다시 확인";
        _refreshButton.Click += async (_, _) =>
        {
            RefreshBrowserWindows();
            await RefreshFieldTripReportsAsync();
            await RefreshAbsenceReportsAsync();
            await RefreshApprovalBadgeAsync();
            await RefreshNiceApprovalsAsync();
            await RefreshEducationDataApprovalsAsync(force: true);
        };
        connectionControls.Controls.Add(_refreshButton, 1, 0);
        StyleButton(_launchBrowserButton, "로그인", 54, Color.FromArgb(49, 124, 213), Color.White);
        _launchBrowserButton.Click += async (_, _) => await LaunchControlledEdgeAsync();
        connectionControls.Controls.Add(_launchBrowserButton, 2, 0);
        StyleButton(_connectButton, "연결", 76, Color.FromArgb(45, 162, 126), Color.White);
        _connectButton.AccessibleName = "브라우저 연결";
        _connectButton.Click += async (_, _) =>
        {
            if (_sourceWindow != IntPtr.Zero)
            {
                DisconnectBrowser(); RefreshBrowserWindows(); return;
            }
            await ConnectSelectedBrowserAsync();
        };
        connectionControls.Controls.Add(_connectButton, 3, 0);
        foreach (Control control in connectionControls.Controls)
        {
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(0, 0, control == _connectButton ? 0 : 4, 0);
        }
        // Native ComboBox keeps its preferred height; center it instead of docking to the top.
        _browserWindows.Dock = DockStyle.None;
        _browserWindows.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _rootLayout.Controls.Add(connectionControls, 1, 0);
        _rootLayout.Controls.Add(_separator, 2, 0);
        BuildTaskButtons();
        _rootLayout.Controls.Add(_topTaskButtonPanel, 3, 0);
        _rootLayout.Controls.Add(_bottomTaskButtonPanel, 5, 0);
        _rootLayout.Controls.Add(_overviewTaskButtonPanel, 6, 0);

        StyleButton(_notificationsButton, string.Empty, 30, Color.FromArgb(241, 244, 248), Color.FromArgb(74, 84, 100));
        _notificationsButton.AccessibleName = "알림";
        _notificationsButton.Click += (_, _) => ToggleNotificationCenter();
        _notificationsButton.Margin = new Padding(4, 0, 0, 0);
        _notificationsButton.Dock = DockStyle.Fill;
        _rootLayout.Controls.Add(_notificationsButton, 7, 0);

        StyleButton(_settingsButton, "\uE713", 30, Color.FromArgb(241, 244, 248), Color.FromArgb(74, 84, 100));
        using (var iconFont = new Font("Segoe Fluent Icons", 12F))
            _settingsButton.Font = new Font(iconFont.Name == "Segoe Fluent Icons"
                ? iconFont.Name : "Segoe MDL2 Assets", 12F, FontStyle.Regular);
        _settingsButton.TextAlign = ContentAlignment.MiddleCenter;
        _settingsButton.AccessibleName = "설정";
        _settingsButton.Click += (_, _) => OpenSettings();
        _settingsButton.Margin = new Padding(4, 0, 0, 0);
        _settingsButton.Dock = DockStyle.Fill;
        _rootLayout.Controls.Add(_settingsButton, 8, 0);
        StyleButton(_closeButton, "X", 30, Color.FromArgb(255, 239, 241), Color.FromArgb(160, 70, 82));
        _closeButton.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
        _closeButton.AccessibleName = _closeToTray ? "트레이로 숨기기" : "테스트본 종료";
        _closeButton.Margin = new Padding(4, 0, 0, 0);
        _closeButton.Dock = DockStyle.Fill;
        _closeButton.Click += (_, _) =>
        {
            if (_topDock?.Enabled == true) _topDock.SetExpanded(false);
            else Close();
        };
        _rootLayout.Controls.Add(_closeButton, 9, 0);
        _statusTip.SetToolTip(_refreshButton, "브라우저 창 목록, 결재 건수 및 교외체험학습 보고서 다시 확인");
        _statusTip.SetToolTip(_settingsButton, "설정");
        _statusTip.SetToolTip(_closeButton, _closeToTray ? "트레이로 숨기기" : "테스트본 종료");
        EnableDragging(_rootLayout);
        EnableDragging(_statusLabel);
        _rootLayout.Layout += (_, _) => UpdateWindowShape();
        _statusLabel.TextChanged += (_, _) => UpdateWindowShape();
        UpdateConnectionControls();
        SetConnectionStatus("연결 안 됨");
    }

    private void ConfigureWindowLayout(PortalDisplayMode mode)
    {
        CloseApprovalMenu();
        CloseNotificationCenter();
        var docked = mode == PortalDisplayMode.TopDock;
        _closeButton.Text = docked ? "▲" : "X";
        _closeButton.AccessibleName = docked ? "메뉴 접기" : _closeToTray ? "트레이로 숨기기" : "테스트본 종료";
        _statusTip.SetToolTip(_closeButton, docked
            ? "메뉴 접기 · 펼침 버튼은 계속 표시됩니다."
            : _closeToTray ? "트레이로 숨기기" : "테스트본 종료");
        var scale = DeviceDpi / 96f;
        int Pixels(int value) => (int)Math.Round(value * scale);
        _rootLayout.SuspendLayout();
        _connectionControls.SuspendLayout();
        try
        {
            // Reparent the same controls so browser selection, progress and handlers survive switching.
            foreach (Control control in _rootLayout.Controls)
            {
                _rootLayout.SetColumnSpan(control, 1);
                _rootLayout.SetRowSpan(control, 1);
            }
            _rootLayout.Controls.Clear();
            _rootLayout.ColumnStyles.Clear();
            _rootLayout.RowStyles.Clear();
            _rootLayout.ColumnCount = docked ? 10 : 7;
            _rootLayout.RowCount = docked ? 1 : 3;
            _rootLayout.Padding = new Padding(Pixels(8), Pixels(docked ? 6 : 4), Pixels(8), Pixels(docked ? 6 : 4));
            _separator.Dock = DockStyle.Fill;
            if (docked)
            {
                foreach (var width in new[] { 30, 251, 8, 163, 3, 163, 102, 32, 32, 32 })
                    _rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Pixels(width)));
                _rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                _rootLayout.Controls.Add(_brandLabel, 0, 0);
                _rootLayout.Controls.Add(_connectionControls, 1, 0);
                _rootLayout.Controls.Add(_separator, 2, 0);
                _rootLayout.Controls.Add(_topTaskButtonPanel, 3, 0);
                _rootLayout.Controls.Add(_bottomTaskButtonPanel, 5, 0);
                _rootLayout.Controls.Add(_overviewTaskButtonPanel, 6, 0);
                _rootLayout.Controls.Add(_notificationsButton, 7, 0);
                _rootLayout.Controls.Add(_settingsButton, 8, 0);
                _rootLayout.Controls.Add(_closeButton, 9, 0);
            }
            else
            {
                foreach (var width in new[] { 102, 0, 10, 176, 52, 32, 34 })
                    _rootLayout.ColumnStyles.Add(width == 0
                        ? new ColumnStyle(SizeType.Percent, 100)
                        : new ColumnStyle(SizeType.Absolute, Pixels(width)));
                _rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                _rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(1)));
                _rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                _rootLayout.Controls.Add(_brandLabel, 0, 0);
                _rootLayout.Controls.Add(_statusLabel, 1, 0);
                _rootLayout.Controls.Add(_separator, 2, 0);
                _rootLayout.SetRowSpan(_separator, 3);
                _rootLayout.Controls.Add(_topTaskButtonPanel, 3, 0);
                _rootLayout.Controls.Add(_bottomTaskButtonPanel, 3, 2);
                _rootLayout.Controls.Add(_connectionControls, 0, 2);
                _rootLayout.SetColumnSpan(_connectionControls, 2);
                _rootLayout.Controls.Add(_overviewTaskButtonPanel, 4, 0);
                _rootLayout.SetRowSpan(_overviewTaskButtonPanel, 3);
                _rootLayout.Controls.Add(_notificationsButton, 5, 0);
                _rootLayout.Controls.Add(_settingsButton, 6, 0);
                _rootLayout.Controls.Add(_closeButton, 6, 2);
            }
            _brandLabel.Image = docked ? _brandIcon : null;
            _brandLabel.Text = docked ? string.Empty : "원클릭업무포털";
            _brandLabel.Cursor = docked ? Cursors.SizeWE : Cursors.SizeAll;
            _brandLabel.ForeColor = Color.FromArgb(42, 106, 190);
            _brandLabel.TextAlign = ContentAlignment.MiddleLeft;
            _brandLabel.Margin = docked ? new Padding(0, 0, Pixels(4), 0) : new Padding(0);
            _connectionControls.ColumnStyles[0].Width = Pixels(docked ? 90 : 96);
            _connectionControls.ColumnStyles[1].Width = Pixels(docked ? 28 : 32);
            _connectionControls.ColumnStyles[2].Width = Pixels(docked ? 61 : 73);
            foreach (var panel in new[] { _topTaskButtonPanel, _bottomTaskButtonPanel })
                panel.ColumnStyles[0].Width = Pixels(docked ? 64 : 72);
            ConfigureOverviewTaskButtonPanel(docked, scale);
            MinimumSize = Size.Empty;
            Size = new Size(Pixels(docked ? WidgetWidth : FloatingWidgetWidth), Pixels(docked ? WidgetHeight : FloatingWidgetHeight));
            MinimumSize = Size;
        }
        finally
        {
            _connectionControls.ResumeLayout(true);
            _rootLayout.ResumeLayout(true);
            PositionApprovalBadge();
        }
    }

    private void ApplyDisplayMode(PortalDisplayMode mode)
    {
        _changingDisplayMode = true;
        try
        {
            _topDock?.Disable();
            _displayMode = mode;
            ConfigureWindowLayout(mode);
            UpdateWindowShape();
            PositionAtSavedLocationOrBottomRight();
            if (mode == PortalDisplayMode.TopDock)
                _topDock?.Enable();
            else
                TopMost = AppPreferences.IsAlwaysOnTopEnabled();
            _dockMenuItem.Checked = mode == PortalDisplayMode.TopDock;
        }
        finally
        {
            _changingDisplayMode = false;
        }
    }
    private void BuildTaskButtons()
    {
        ConfigureTaskButtonPanel(_topTaskButtonPanel);
        ConfigureTaskButtonPanel(_bottomTaskButtonPanel);
        _overviewTaskButtonPanel.Dock = DockStyle.Fill;
        _overviewTaskButtonPanel.Padding = new Padding(0);

        var tasks = PortalTaskCatalog.All;
        for (var index = 0; index < tasks.Count; index++)
        {
            var task = tasks[index];
            var button = new GlassTaskButton
            {
                Text = task.Name,
            };
            StyleButton(
                button,
                task.Name,
                72,
                GetTaskButtonColor(task.Kind),
                Color.FromArgb(45, 52, 64));
            button.Margin = new Padding(0);
            button.Dock = DockStyle.Fill;
            button.Click += async (_, _) =>
            {
                if (task.Kind == PortalTaskKind.Approval) await RequestApprovalActionAsync();
                else await RunWorkflowAsync(task.Kind);
            };
            if (task.Kind == PortalTaskKind.Approval)
            {
                _approvalButton = button;
                SetApprovalBadge(null, "브라우저 연결 후 결재대기 건수를 확인합니다.");
            }
            if (task.Kind == PortalTaskKind.Budget)
                _statusTip.SetToolTip(button, "학교회계 · 사업별 예산현황 조회");
            _taskButtons.Add(button);
            if (index < 6)
                (index < 3 ? _topTaskButtonPanel : _bottomTaskButtonPanel).Controls.Add(button, (index % 3) * 2, 0);
            else
                _overviewTaskButtonPanel.Controls.Add(button);
        }
    }

    private static Color GetTaskButtonColor(PortalTaskKind taskKind)
    {
        return taskKind switch
        {
            PortalTaskKind.NiceHome => ColorTranslator.FromHtml("#7DA9FF"),
            PortalTaskKind.EdufineHome => ColorTranslator.FromHtml("#E5EFC9"),
            PortalTaskKind.Approval => ColorTranslator.FromHtml("#DCCEF7"),
            PortalTaskKind.Budget => ColorTranslator.FromHtml("#F9D9BD"),
            _ => Color.FromArgb(241, 244, 248),
        };
    }

    private static void ConfigureTaskButtonPanel(TableLayoutPanel panel)
    {
        panel.ColumnCount = 5;
        panel.RowCount = 1;
        panel.Dock = DockStyle.Fill;
        // 시스템 버튼은 64px, 업무 버튼은 약 48px로 표시합니다.
        // 소수점 여백 대신 실제 정수 픽셀 간격을 사용합니다.
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Height = 28;
        panel.Margin = new Padding(0);
        panel.Padding = new Padding(0);
    }

    private void ConfigureOverviewTaskButtonPanel(bool docked, float scale)
    {
        var panel = _overviewTaskButtonPanel;
        var buttons = panel.Controls.Cast<Control>().ToArray();
        panel.SuspendLayout();
        try
        {
            panel.Controls.Clear();
            panel.ColumnStyles.Clear();
            panel.RowStyles.Clear();
            panel.ColumnCount = docked ? 3 : 1;
            panel.RowCount = docked ? 1 : 3;
            panel.Margin = new Padding((int)Math.Round((docked ? 3 : 1) * scale), 0, 0, 0);
            panel.Padding = new Padding(0);
            if (docked)
            {
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, scale));
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            }
            else
            {
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                panel.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                panel.RowStyles.Add(new RowStyle(SizeType.Absolute, scale));
                panel.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            }
            for (var index = 0; index < buttons.Length; index++)
            {
                buttons[index].Padding = new Padding(0);
                panel.Controls.Add(buttons[index], docked ? index * 2 : 0, docked ? 0 : index * 2);
            }
        }
        finally
        {
            panel.ResumeLayout(true);
        }
    }

    private static void StyleButton(Button button, string text, int width, Color backColor, Color foreColor)
    {
        button.Text = text;
        button.Width = width;
        button.Height = 28;
        button.Margin = new Padding(1, 0, 1, 0);
        button.Padding = new Padding(0);
        button.Font = new Font("맑은 고딕", 9F, FontStyle.Regular);
        button.ForeColor = foreColor;
        button.BackColor = backColor;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(220, 225, 232);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(228, 238, 251);
        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(215, 229, 247);
        button.UseVisualStyleBackColor = false;
    }

    private static Panel CreateSeparator()
    {
        return new Panel
        {
            Width = 1,
            Height = 28,
            BackColor = Color.FromArgb(224, 228, 235),
            Margin = new Padding(4, 0, 5, 0),
        };
    }

    private void EnableDragging(Control root)
    {
        if (root is not Button and not ComboBox and not CheckBox and not TrackBar)
        {
            root.MouseDown += (_, eventArgs) =>
            {
                if (eventArgs.Button != MouseButtons.Left)
                {
                    return;
                }

                if (_topDock?.Enabled == true) return;
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, NativeMethods.HTCAPTION, IntPtr.Zero);
            };
        }

        foreach (Control child in root.Controls)
        {
            EnableDragging(child);
        }
    }

    internal void ShowUpdateAnnouncement(bool force = false, bool preview = false)
    {
        if (UpdateAnnouncement.Show(this, force, preview: preview))
            OpenSettings();
    }

    private void OpenSettings()
    {
        CloseApprovalMenu();
        using var dialog = new SettingsForm(
            AppPreferences.IsWindowsStartupEnabled(),
            AppPreferences.IsPortalAutoRefreshEnabled(),
            AppPreferences.IsUsageTelemetryEnabled(),
            AppPreferences.IsAlwaysOnTopEnabled(),
            AppPreferences.GetEducationOfficeCode(),
            AppPreferences.GetWindowOpacityPercent(),
            _displayMode,
            AppPreferences.GetLoginBrowser(),
            AppPreferences.IsNiceApprovalMenuEnabled(),
            AppPreferences.AreEducationDataNotificationsEnabled);
        var wasExpanded = _topDock?.IsExpanded == true;
        using var autoHidePause = _topDock?.SuspendAutoHide();
        dialog.WindowOpacityPreviewChanged += (_, _) =>
            _background?.SetOpacityPercent(dialog.WindowOpacityPercent);
        dialog.EducationDataOpenRequested += async (_, _) => await OpenEducationDataFromSettingsAsync(dialog);
        if (_topDock?.Enabled == true) _topDock.SetExpanded(true);
        try
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var previousEducationOfficeCode = AppPreferences.GetEducationOfficeCode();
            var educationOfficeChanged = !string.Equals(
                previousEducationOfficeCode,
                dialog.EducationOfficeCode,
                StringComparison.OrdinalIgnoreCase);
            AppPreferences.SetEducationOfficeCode(dialog.EducationOfficeCode);
            var savedEducationOfficeCode = AppPreferences.GetEducationOfficeCode();
            if (!string.Equals(savedEducationOfficeCode, dialog.EducationOfficeCode, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("소속 교육청 설정이 올바르게 저장되지 않았습니다.");
            }

            if (dialog.WindowsStartupEnabled != AppPreferences.IsWindowsStartupEnabled())
                AppPreferences.SetWindowsStartupEnabled(dialog.WindowsStartupEnabled);
            AppPreferences.SetPortalAutoRefreshEnabled(dialog.PortalAutoRefreshEnabled);
            AppPreferences.SetUsageTelemetryEnabled(dialog.UsageTelemetryEnabled);
            AppPreferences.SetAlwaysOnTopEnabled(dialog.AlwaysOnTopEnabled);
            AppPreferences.SetWindowOpacityPercent(dialog.WindowOpacityPercent);
            if (_displayMode != dialog.DisplayMode)
                AppPreferences.SetDisplayMode(dialog.DisplayMode);
            AppPreferences.SetLoginBrowser(dialog.LoginBrowser);
            AppPreferences.SetNiceApprovalMenuEnabled(dialog.NiceApprovalMenuEnabled);
            foreach (var (officeCode, enabled) in dialog.EducationDataChanges)
                AppPreferences.SetEducationDataNotificationsEnabled(officeCode, enabled);
            RefreshApprovalActionPresentation();
            ApplyWindowOpacity();
            if (_displayMode != dialog.DisplayMode)
                ApplyDisplayMode(dialog.DisplayMode);
            TopMost = _topDock?.Enabled == true || dialog.AlwaysOnTopEnabled;
            if (educationOfficeChanged && _sourceWindow != IntPtr.Zero)
            {
                DisconnectBrowser();
                SetStatus("교육청이 변경되었습니다. 새 로그인 창을 열어 주세요.");
            }
            else
            {
                SetStatus("설정을 저장했습니다.");
            }
            UpdateAutoRefreshTimer();
            AppLogger.Info("Preferences", $"설정을 저장했습니다. 교육청={savedEducationOfficeCode}");
        }
        catch (Exception exception)
        {
            AppLogger.Error("Preferences", "설정 저장 실패", exception);
            MessageBox.Show(this, exception.Message, "설정 저장 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            // A slider preview is temporary until OK. Cancel, Escape, the window's X,
            // or a failed save restores the value actually stored in preferences.
            ApplyWindowOpacity();
            if (!wasExpanded && _topDock?.Enabled == true) _topDock.SetExpanded(false);
            RefreshApprovalActionPresentation();
        }
    }

    private void ApplyWindowOpacity()
    {
        Opacity = 1;
        _background?.SetOpacityPercent(AppPreferences.GetWindowOpacityPercent());
    }

    private async Task OpenEducationDataFromSettingsAsync(SettingsForm dialog)
    {
        var office = EducationOfficeCatalog.GetByCode(dialog.EducationOfficeCode);
        if (!office.SupportsEducationDataNotifications || !dialog.EducationDataNotificationsEnabled) return;
        if (!IsBrowserConnected() || _devToolsPort is not int port
            || !string.Equals(_connectedEducationOfficeCode, office.Code, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(AppPreferences.GetEducationOfficeCode(), office.Code, StringComparison.OrdinalIgnoreCase))
        {
            dialog.SetEducationDataHint($"저장 후 {office.Name} 업무포털에 연결하면 탭을 엽니다.");
            return;
        }
        if (_settingsEducationDataOpen is { IsCancellationRequested: false })
        {
            dialog.SetEducationDataHint("교데통 탭 열기를 이미 요청했습니다.");
            return;
        }

        var generation = _connectionGeneration;
        bool SameConnection() => !_isClosing && generation == _connectionGeneration
            && port == _devToolsPort && IsBrowserConnected()
            && string.Equals(_connectedEducationOfficeCode, office.Code, StringComparison.OrdinalIgnoreCase);
        bool SameSelection() => dialog.EducationDataNotificationsEnabled
            && string.Equals(dialog.EducationOfficeCode, office.Code, StringComparison.OrdinalIgnoreCase);
        bool CanUpdateHint() => !dialog.IsDisposed && !dialog.Disposing && SameSelection();
        using var opening = new CancellationTokenSource();
        void OnDialogClosed(object? sender, FormClosedEventArgs e)
        {
            if (dialog.DialogResult != DialogResult.OK || !SameSelection())
                opening.Cancel();
        }
        dialog.FormClosed += OnDialogClosed;
        _settingsEducationDataOpen = opening;
        dialog.SetEducationDataHint(_workflowRunning ? "현재 작업이 끝나면 교데통 탭을 엽니다." : "교데통 탭을 확인하고 있습니다.");
        try
        {
            // A tray settings dialog can also be opened during connection setup.
            while (_workflowRunning && SameConnection())
                await Task.Delay(150, opening.Token);
            await _portalOperationGate.WaitAsync(opening.Token);
            bool opened;
            try
            {
                if (!SameConnection() || !(dialog.IsDisposed
                    ? AppPreferences.AreEducationDataNotificationsEnabled(office.Code) : SameSelection())) return;
                var controller = new PortalWorkflowController(port, office, _ => { });
                opened = await controller.TryPrepareEducationDataAsync(opening.Token);
            }
            finally
            {
                _portalOperationGate.Release();
            }

            if (!SameConnection() || opening.IsCancellationRequested) return;
            var message = opened ? "교데통 탭이 열려 있습니다." : "교데통 탭을 확인하지 못했습니다. 업무포털 메뉴를 확인해 주세요.";
            if (CanUpdateHint()) dialog.SetEducationDataHint(message);
            else if (dialog.IsDisposed && !opened) SetConnectionStatus(message);
        }
        catch (OperationCanceledException) when (opening.IsCancellationRequested) { }
        finally
        {
            dialog.FormClosed -= OnDialogClosed;
            if (ReferenceEquals(_settingsEducationDataOpen, opening)) _settingsEducationDataOpen = null;
        }
    }

    private void UpdateAutoRefreshTimer()
    {
        if (AppPreferences.IsPortalAutoRefreshEnabled() && _sourceWindow != IntPtr.Zero && _devToolsPort is not null)
        {
            _portalSessionTimer.Start();
            // 연결 직후 또는 설정 저장 직후에는 첫 타이머 틱까지 기다리지 않고
            // 이미 임박한 공식 연장 버튼을 즉시 확인합니다.
            if (!_workflowRunning)
            {
                _ = CheckPortalSessionsInBackgroundAsync();
            }
        }
        else
        {
            _portalSessionTimer.Stop();
            _sessionCheckCancellationSource?.Cancel();
        }
        UpdateApprovalMonitoring();
        UpdateFieldTripReportMonitoring();
        UpdateAbsenceReportMonitoring();
        UpdateNiceApprovalMonitoring();
        UpdateEducationDataApprovalMonitoring();
    }

    private void PositionAtBottomRight()
    {
        var workingArea = Screen.FromControl(this).WorkingArea;
        Location = new Point(
            Math.Max(workingArea.Left, workingArea.Right - Width - 14),
            Math.Max(workingArea.Top, workingArea.Bottom - Height - 14));
    }

    private void PositionAtSavedLocationOrBottomRight()
    {
        var savedLocation = AppPreferences.GetWindowLocation();
        if (savedLocation is Point location
            && Screen.AllScreens.Any(screen => screen.WorkingArea.Contains(new Rectangle(location, Size))))
        {
            Location = location;
            return;
        }

        PositionAtBottomRight();
    }

    private void KeepWindowWithinWorkingArea()
    {
        if (_topDock?.Enabled == true) { _topDock.Reposition(); return; }
        if (!IsHandleCreated || Width <= 0 || Height <= 0)
        {
            return;
        }

        var workingArea = Screen.FromControl(this).WorkingArea;
        var maxLeft = Math.Max(workingArea.Left, workingArea.Right - Width);
        var maxTop = Math.Max(workingArea.Top, workingArea.Bottom - Height);
        var nextLocation = new Point(
            Math.Clamp(Left, workingArea.Left, maxLeft),
            Math.Clamp(Top, workingArea.Top, maxTop));
        if (Location != nextLocation)
        {
            Location = nextLocation;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateWindowShape();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) UpdateWindowShape();
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg == 0x0047) // WM_WINDOWPOSCHANGED, including changes to TopMost/z-order.
            _background?.Synchronize();
    }

    private void UpdateWindowShape()
    {
        if (!IsHandleCreated || _applyingWindowShape || Width <= 0 || Height <= 0)
        {
            return;
        }

        try
        {
            _applyingWindowShape = true;
            var oldRegion = Region;
            var foreground = PortalWindowShape.CreateForeground(this);
            if (_displayMode == PortalDisplayMode.TopDock)
            {
                using var outline = PortalWindowShape.Create(Size, DeviceDpi);
                foreground.Intersect(outline);
            }
            Region = foreground;
            oldRegion?.Dispose();
        }
        finally
        {
            _applyingWindowShape = false;
            _topDock?.Reposition();
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && _topDock?.Enabled == true)
        {
            _topDock.SetExpanded(false);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void RefreshBrowserWindows()
    {
        var previousHandle = (_browserWindows.SelectedItem as BrowserWindowItem)?.Handle ?? _sourceWindow;
        var windows = BrowserWindowFinder.FindVisibleBrowserWindows();

        _browserWindows.BeginUpdate();
        try
        {
            _browserWindows.Items.Clear();
            foreach (var window in windows)
            {
                _browserWindows.Items.Add(window);
            }

            var previousIndex = windows.FindIndex(window => window.Handle == previousHandle);
            if (previousIndex >= 0)
            {
                _browserWindows.SelectedIndex = previousIndex;
            }
            else if (_browserWindows.Items.Count > 0)
            {
                _browserWindows.SelectedIndex = 0;
            }
        }
        finally
        {
            _browserWindows.EndUpdate();
        }

        if (_sourceWindow != IntPtr.Zero)
        {
            SetConnectionStatus($"{_connectedProcessName ?? "브라우저"} 연결됨");
        }
        else
        {
            SetConnectionStatus(windows.Count == 0 ? "브라우저 없음" : "연결 안 됨");
        }
    }

    private async Task ConnectSelectedBrowserAsync()
    {
        using var autoHidePause = _topDock?.SuspendAutoHide();
        if (_browserWindows.SelectedItem is not BrowserWindowItem selected)
        {
            MessageBox.Show(this, "연결할 Chrome 또는 Edge 창을 선택하십시오.", "브라우저 창 선택", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        NativeMethods.GetWindowThreadProcessId(selected.Handle, out var selectedProcessId);
        if (selectedProcessId == 0 || !NativeMethods.IsWindow(selected.Handle))
        {
            RefreshBrowserWindows();
            MessageBox.Show(this, "선택한 브라우저 창이 더 이상 존재하지 않습니다.", "연결 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ResetNotificationObservations();
        _sourceWindow = selected.Handle;
        _connectionGeneration++;
        _sourceTransparent = false;
        _sourceExtendedStyle = NativeMethods.GetWindowLong(selected.Handle, NativeMethods.GWL_EXSTYLE);
        _connectedProcessName = selected.DisplayName;
        _devToolsPort = null;
        _connectedEducationOfficeCode = null;

        _workflowRunning = true;
        _workflowCancellationSource = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        UpdateConnectionControls();
        var keepPendingTaskAfterFailure = false;
        SessionNotice? sessionNotice = null;

        try
        {
            SetConnectionStatus($"{selected.DisplayName} 연결 확인 중");
            var educationOffice = EducationOfficeCatalog.GetByCode(AppPreferences.GetEducationOfficeCode());
            AppLogger.Info("Connection", $"제어 채널 확인: version={UpdateAnnouncement.CurrentVersion}, "
                + $"office={educationOffice.Code}, process={selected.ProcessName}");
            var discovery = await DevToolsDiscovery.InspectPortalPortsAsync(
                educationOffice,
                BrowserSupport.FromProcessName(selected.ProcessName),
                _workflowCancellationSource.Token);
            discovery = await BrowserEndpointOwner.ForProcessAsync(discovery, selectedProcessId,
                BrowserSupport.FromProcessName(selected.ProcessName), _workflowCancellationSource.Token);
            NativeMethods.GetWindowThreadProcessId(selected.Handle, out var currentProcessId);
            if (currentProcessId != selectedProcessId || !NativeMethods.IsWindow(selected.Handle))
            {
                ResetFailedBrowserConnection();
                throw new InvalidOperationException("선택한 브라우저 창이 변경되었습니다. 창 목록을 새로고침한 뒤 다시 선택해 주세요.");
            }
            _devToolsPort = discovery.Port;
            _connectedEducationOfficeCode = discovery.Port.HasValue ? educationOffice.Code : null;
            if (_devToolsPort is null)
            {
                keepPendingTaskAfterFailure = _pendingTaskKind is not null;
                ResetFailedBrowserConnection();
                var loginWindowSelected = await TrySelectVerifiedLoginWindowAsync(
                    BrowserSupport.FromProcessName(selected.ProcessName), discovery, _workflowCancellationSource.Token);
                SetConnectionStatus("연결 실패 · 원인 안내 확인");
                MessageBox.Show(
                    this,
                    EdgeChannelDiagnostics.DescribeFailure(educationOffice, discovery,
                        BrowserSupport.FromProcessName(selected.ProcessName), loginWindowSelected),
                    "자동화 연결 필요",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                var controller = new PortalWorkflowController(
                    _devToolsPort.Value,
                    educationOffice,
                    message =>
                    {
                        AppLogger.Info("Progress", message);
                        SetConnectionStatus(message);
                    });
                await controller.PrepareApplicationTargetsAsync(_workflowCancellationSource.Token,
                    afterNiceReady: async token =>
                    {
                        await CheckFieldTripReportsOnConnectAsync(_devToolsPort.Value, educationOffice, token);
                        await CheckAbsenceReportsOnConnectAsync(_devToolsPort.Value, educationOffice, token);
                    });
                await CheckNiceApprovalsOnConnectAsync(_workflowCancellationSource.Token);
                if (educationOffice.SupportsEducationDataNotifications && AppPreferences.AreEducationDataNotificationsEnabled(educationOffice.Code))
                {
                    SetConnectionStatus("교데통 탭 확인 중");
                    // Core preparation has finished. Allow the optional lookup its own short
                    // timeout while keeping the same token for closing or disconnecting.
                    _workflowCancellationSource.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (!await controller.TryPrepareEducationDataAsync(_workflowCancellationSource.Token))
                    {
                        sessionNotice = new SessionNotice("교데통 탭 확인",
                            "교데통 탭을 확인하지 못했습니다. ‘원본 열기’로 업무포털의 교육행정데이터통합관리 또는 교육데이터포털 메뉴와 로그인 상태를 확인해 주세요.\r\n\r\n나이스와 K-에듀파인은 계속 이용하실 수 있습니다.");
                    }
                }
                UpdateAutoRefreshTimer();
                AppLogger.Info(
                    "Connection",
                    AppPreferences.IsPortalAutoRefreshEnabled()
                        ? "나이스·K-에듀파인 세션 자동 연장 감시를 시작했습니다."
                        : "설정에 따라 세션 자동 연장 감시를 시작하지 않습니다.");
                NativeMethods.ShowWindowAsync(_sourceWindow, NativeMethods.SW_MINIMIZE);
                SetConnectionStatus($"{selected.DisplayName} 연결됨");
            }
        }
        catch (OperationCanceledException) when (_isClosing)
        {
            _connectionGeneration++;
            _sourceWindow = IntPtr.Zero;
            _connectedProcessName = null;
            _devToolsPort = null;
            _connectedEducationOfficeCode = null;
        }
        catch (PortalSessionExpiredException exception)
        {
            keepPendingTaskAfterFailure = _pendingTaskKind is not null;
            _pendingTaskSystemName = keepPendingTaskAfterFailure ? exception.SystemName : null;
            if (_confirmedExpiredSystems.Add(exception.SystemName) && exception.SystemName == "K-에듀파인")
                ResetNotificationObservations();
            if (exception.SystemName == "나이스") { CancelFieldTripReportReadForExpiredSession(); CancelAbsenceReportReadForExpiredSession(); CancelNiceApprovalReadForExpiredSession(); }
            AppLogger.Error("Connection", $"{exception.SystemName} 세션 종료 상태지만 브라우저 연결과 다른 시스템 감시는 유지합니다.", exception);
            if (_sourceWindow != IntPtr.Zero && NativeMethods.IsWindow(_sourceWindow))
            {
                NativeMethods.ShowWindowAsync(_sourceWindow, NativeMethods.SW_MAXIMIZE);
                NativeMethods.SetForegroundWindow(_sourceWindow);
            }

            SetConnectionStatus($"{exception.SystemName} 재로그인 필요");
            UpdateAutoRefreshTimer();
            sessionNotice = new SessionNotice(
                $"{exception.SystemName} 재로그인 필요",
                exception.Message + "\r\n\r\n"
                + "다시 로그인하면 다음 세션 점검에서 복구를 확인한 뒤 대기 중인 업무 요청을 한 번만 이어서 실행합니다.",
                IsSessionStatus: true);
        }
        catch (Exception exception)
        {
            AppLogger.Error("Connection", "브라우저 연결 준비 실패", exception);
            if (_sourceWindow != IntPtr.Zero && NativeMethods.IsWindow(_sourceWindow))
            {
                NativeMethods.ShowWindowAsync(_sourceWindow, NativeMethods.SW_MAXIMIZE);
                NativeMethods.SetForegroundWindow(_sourceWindow);
            }

            ResetFailedBrowserConnection();
            SetConnectionStatus("연결 실패");
            var policyHints = EdgeChannelDiagnostics.DescribePolicyHints(BrowserSupport.FromProcessName(selected.ProcessName));
            MessageBox.Show(this, exception.Message
                + (string.IsNullOrEmpty(policyHints) ? "" : "\r\n\r\n" + policyHints)
                + "\r\n\r\n문의하실 때 아래 로그 파일을 함께 전달해 주세요.\r\n" + AppLogger.CurrentLogPath,
                "업무 시스템 준비 실패", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _workflowCancellationSource?.Dispose();
            _workflowCancellationSource = null;
            _workflowRunning = false;
            if (!_isClosing && !IsDisposed && !Disposing)
            {
                UpdateConnectionControls();
                UpdateAutoRefreshTimer();
            }
            if (!keepPendingTaskAfterFailure)
            {
                RunPendingTaskIfAny();
            }
        }

        if (sessionNotice is not null)
        {
            ShowSessionNotice(sessionNotice.Title, sessionNotice.Message, sessionNotice.IsSessionStatus);
        }
    }

    private void ResetFailedBrowserConnection()
    {
        _sourceWindow = IntPtr.Zero;
        _sourceTransparent = false;
        _connectedProcessName = null;
        _devToolsPort = null;
        _connectedEducationOfficeCode = null;
        _connectionGeneration++;
    }

    private async Task LaunchControlledEdgeAsync()
    {
        using var autoHidePause = _topDock?.SuspendAutoHide();
        if (_workflowRunning) return;
        _workflowRunning = true;
        UpdateConnectionControls();
        try
        {
            var educationOffice = EducationOfficeCatalog.GetByCode(AppPreferences.GetEducationOfficeCode());
            var browser = AppPreferences.GetLoginBrowser();
            var browserName = BrowserSupport.GetDisplayName(browser);
            var reusedPort = await ControlledEdgeLauncher.TryReusePortAsync(educationOffice, browser);
            if (reusedPort is not null)
            {
                if (_isClosing || IsDisposed || Disposing) return;
                ResetNotificationObservations();
                SetStatus("업무포털 로그인 창을 열었습니다. 로그인 후 연결을 눌러 주세요.");
                await Task.Delay(500);
                if (_isClosing || IsDisposed || Disposing) return;
                RefreshBrowserWindows();
                await SelectLaunchedPortalEdgeWithVerifiedOwnerAsync(browser, reusedPort.Value);
                return;
            }

            if (_isClosing || IsDisposed || Disposing) return;
            var port = ControlledEdgeLauncher.FindAvailablePort();
            var startInfo = BrowserSupport.CreateStartInfo(browser, port, educationOffice);
            if (!EdgeIntegrationPolicy.PrepareControlledProfile(educationOffice, browser))
            {
                SetStatus($"로그인 창의 권한 설정을 준비하지 못했습니다. 원클릭에서 연 {browserName}를 닫은 뒤 다시 시도해 주세요.");
                MessageBox.Show(this,
                    "인증서 로그인에 필요한 브라우저 권한을 설정하지 못했습니다.\n\n"
                    + $"원클릭의 '로그인'으로 연 {browserName} 창을 모두 닫은 뒤 다시 '로그인'을 눌러 주세요.\n\n"
                    + "현재 창에서 진행하려면 주소창 왼쪽 사이트 정보 → 이 사이트에 대한 사용 권한에서 "
                    + "로컬 네트워크 접근을 허용한 뒤 새로고침해 주세요.",
                    "로그인 권한 설정 안내", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using var launchedProcess = Process.Start(startInfo);
            ResetNotificationObservations();

            SetStatus("업무포털 로그인 창의 연결 채널을 확인하고 있습니다.");
            var probe = await WaitForLaunchedEdgeChannelAsync(port, educationOffice, browser);
            if (_isClosing || IsDisposed || Disposing) return;
            RefreshBrowserWindows();
            await SelectLaunchedPortalEdgeWithVerifiedOwnerAsync(browser, port);
            if (probe.Status is DevToolsProbeStatus.Ready or DevToolsProbeStatus.NoPortalTarget)
            {
                AppLogger.Info("BrowserLaunch", $"로그인 창 제어 채널 준비 완료: browser={browserName}, port={port}, office={educationOffice.Code}");
                SetStatus("업무포털 로그인 창을 열었습니다. 로그인 후 연결을 눌러 주세요.");
            }
            else
            {
                SetStatus("로그인 창의 연결 채널 확인 실패 · 원인 안내 확인");
                MessageBox.Show(this, EdgeChannelDiagnostics.DescribeFailure(educationOffice,
                    new DevToolsDiscoveryResult(null, new[] { probe }), browser),
                    "로그인 창 연결 확인", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception exception)
        {
            if (_isClosing || IsDisposed || Disposing) return;
            AppLogger.Error("BrowserLaunch", "로그인 창 준비 실패", exception);
            MessageBox.Show(this, exception.Message, "브라우저 실행 실패", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _workflowRunning = false;
            if (!_isClosing && !IsDisposed && !Disposing) UpdateConnectionControls();
        }
    }

    private async Task<DevToolsPortProbe> WaitForLaunchedEdgeChannelAsync(int port, EducationOffice office,
        PortalBrowser browser = PortalBrowser.Edge)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var last = new DevToolsPortProbe(port, DevToolsProbeStatus.Unreachable, Array.Empty<string>());
        try
        {
            while (!_isClosing && !IsDisposed && !Disposing)
            {
                last = await DevToolsDiscovery.ProbePortAsync(port, office, cancellation.Token, browser);
                if (last.Status is DevToolsProbeStatus.Ready or DevToolsProbeStatus.NoPortalTarget) return last;
                await Task.Delay(300, cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Keep the last bounded probe result for the actionable failure notice.
        }
        return last;
    }

    private async Task<bool> TrySelectVerifiedLoginWindowAsync(PortalBrowser browser, DevToolsDiscoveryResult discovery,
        CancellationToken cancellationToken = default)
    {
        if (_sourceWindow != IntPtr.Zero || discovery.Port is not null || _isClosing || IsDisposed || Disposing) return false;
        var candidates = discovery.Probes.Where(probe => probe.Status is
            DevToolsProbeStatus.WindowMismatch or DevToolsProbeStatus.WindowOwnerUnavailable
                or DevToolsProbeStatus.Ambiguous or DevToolsProbeStatus.Ready)
            .ToArray();
        if (candidates.Length != 1) return false;
        var candidate = candidates[0];
        if (candidate.Status != DevToolsProbeStatus.WindowMismatch
            || candidate.EndpointProcessId is not uint expectedOwner || expectedOwner == 0) return false;
        var owner = await BrowserEndpointOwner.ResolveProcessIdAsync(candidate.Port, browser, cancellationToken);
        if (owner != expectedOwner || _isClosing || IsDisposed || Disposing) return false;

        RefreshBrowserWindows();
        SelectLaunchedPortalEdge(browser, candidate.Port, expectedOwner);
        if (_browserWindows.SelectedItem is BrowserWindowItem selected
            && IsWindowOwnedBy(selected.Handle, expectedOwner))
        {
            // Select only for review and a manual retry; never connect to another window here.
            AppLogger.Info("BrowserChannel", $"로그인 창 재선택: Browser={BrowserSupport.GetDisplayName(browser)}, "
                + $"Port={candidate.Port}, EndpointProcessId={candidate.EndpointProcessId}");
            return true;
        }
        _browserWindows.SelectedItem = null;
        return false;
    }

    private async Task SelectLaunchedPortalEdgeWithVerifiedOwnerAsync(PortalBrowser browser, int port)
    {
        if (_sourceWindow != IntPtr.Zero || _isClosing || IsDisposed || Disposing) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var owner = await BrowserEndpointOwner.ResolveProcessIdAsync(port, browser, cancellation.Token);
        if (_sourceWindow != IntPtr.Zero || _isClosing || IsDisposed || Disposing) return;
        RefreshBrowserWindows();
        SelectLaunchedPortalEdge(browser, port, owner);
    }

    private void SelectLaunchedPortalEdge(PortalBrowser browser = PortalBrowser.Edge, int? port = null,
        uint? verifiedOwner = null)
    {
        if (_sourceWindow != IntPtr.Zero) return;
        var owner = verifiedOwner ?? (port is not null ? BrowserEndpointOwner.FindListeningProcessId(port.Value) : null);
        var candidates = _browserWindows.Items.Cast<BrowserWindowItem>()
            .Where(window => string.Equals(window.ProcessName, BrowserSupport.GetProcessName(browser), StringComparison.OrdinalIgnoreCase)
                && (port is not null ? owner is > 0 && IsWindowOwnedBy(window.Handle, owner.Value)
                    : window.Title.Contains("업무포털", StringComparison.Ordinal)))
            .ToArray();
        _browserWindows.SelectedItem = candidates.Length == 1 ? candidates[0] : null;
    }

    private static bool IsWindowOwnedBy(IntPtr handle, uint processId)
    {
        NativeMethods.GetWindowThreadProcessId(handle, out var owner);
        return owner == processId;
    }

    /// <summary>
    /// 외부에서 들어온 요청을 업무 버튼과 같은 동작으로 연결합니다.
    /// 업무 종류가 없으면 실행 중인 창만 앞으로 가져옵니다.
    /// </summary>
    internal void RequestPortalTask(PortalTaskKind? taskKind)
    {
        if (_isClosing || IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => RequestPortalTask(taskKind));
            return;
        }

        BringWidgetToFront();
        if (taskKind is not { } requestedTask)
        {
            return;
        }

        if (!IsBrowserConnected())
        {
            _pendingTaskKind = requestedTask;
            _pendingTaskSystemName = null;
            SetStatus($"{PortalTaskCatalog.GetName(requestedTask)} 요청을 받았습니다. 브라우저에 연결하면 이어서 진행합니다.");
            return;
        }

        _ = RunWorkflowAsync(requestedTask);
    }

    private bool IsBrowserConnected()
    {
        return _sourceWindow != IntPtr.Zero
            && NativeMethods.IsWindow(_sourceWindow)
            && _devToolsPort is not null;
    }

    private void BringWidgetToFront()
    {
        try
        {
            Show();
            KeepWindowWithinWorkingArea();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }

            _topDock?.SetExpanded(true);
            Activate();
        }
        catch (Exception exception)
        {
            AppLogger.Error("Application", "조작창을 앞으로 가져오지 못했습니다.", exception);
        }
    }

    private void RunPendingTaskIfAny()
    {
        if (_pendingTaskKind is not { } pendingTask)
        {
            return;
        }

        _pendingTaskKind = null;
        _pendingTaskSystemName = null;
        if (_isClosing || IsDisposed || Disposing || !IsBrowserConnected())
        {
            return;
        }

        BeginInvoke(() => _ = RunWorkflowAsync(pendingTask));
    }

    private async Task<bool> RunWorkflowAsync(PortalTaskKind taskKind)
    {
        CloseApprovalMenu();
        using var autoHidePause = _topDock?.SuspendAutoHide();
        if (_sourceWindow == IntPtr.Zero || !NativeMethods.IsWindow(_sourceWindow))
        {
            MessageBox.Show(this, "먼저 로그인된 Chrome 또는 Edge 창에 연결해 주세요.", "브라우저 연결 필요", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        if (_devToolsPort is null)
        {
            MessageBox.Show(this, "'로그인'으로 연 브라우저에서 업무포털에 로그인한 뒤 다시 연결해 주세요.", "자동화 연결 필요", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        if (_workflowRunning)
        {
            return false;
        }

        // Preserve the user's click authority before the first asynchronous wait.
        // Only the process owning both the connected window and CDP port is allowed.
        // _connectedProcessName is a display label ("Edge"), not a process name.
        BrowserForeground.GrantToBrowser(_sourceWindow, _devToolsPort.Value, expectedProcessName: null);
        _sessionCheckCancellationSource?.Cancel();
        _approvalBadgeCancellationSource?.Cancel();
        _fieldTripReportCancellationSource?.Cancel();
        _absenceReportCancellationSource?.Cancel();
        _niceApprovalCancellationSource?.Cancel();
        _topDock?.SetExpanded(false);
        _workflowRunning = true;
        _workflowCancellationSource = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        UpdateConnectionControls();
        var gateAcquired = false;
        SessionNotice? sessionNotice = null;
        var completed = false;
        WorkflowResult? presentedBrowser = null;
        var presentationPort = _devToolsPort.Value;
        try
        {
            await _portalOperationGate.WaitAsync(_workflowCancellationSource.Token);
            gateAcquired = true;
            MakeSourceWindowTransparent();
            var educationOffice = EducationOfficeCatalog.GetByCode(AppPreferences.GetEducationOfficeCode());
            var controller = new PortalWorkflowController(
                _devToolsPort.Value,
                educationOffice,
                message =>
                {
                    AppLogger.Info("Progress", message);
                    SetStatus(message);
                },
                MakeSourceWindowTransparent);
            var result = await controller.RunAsync(taskKind, _workflowCancellationSource.Token);

            if (!result.KeepActivatedBrowser && result.ForegroundWindow != IntPtr.Zero && NativeMethods.IsWindow(result.ForegroundWindow))
            {
                MinimizeSourceWindow();
                NativeMethods.ShowWindowAsync(result.ForegroundWindow, NativeMethods.SW_MAXIMIZE);
                NativeMethods.SetForegroundWindow(result.ForegroundWindow);
            }
            else if (result.KeepActivatedBrowser)
            {
                // Use the actual target captured after native/tab focus confirmation.
                // The connected portal may belong to a different browser window.
                RestoreSourceWindowOpacity();
                autoHidePause?.Dispose();
                await BrowserForeground.EnsureWindowForegroundAsync(
                    result.ForegroundWindow, presentationPort, _workflowCancellationSource.Token);
                presentedBrowser = result;
            }
            else
            {
                RestoreSourceWindow();
            }
            if (!result.KeepActivatedBrowser)
            {
                SetStatus(result.Message);
                completed = true;
            }
        }
        catch (BrowserForegroundException exception)
        {
            RestoreSourceWindowOpacity();
            AppLogger.Error("BrowserFocus", "업무 브라우저 전면 표시를 확인하지 못했습니다.", exception);
            SetStatus("브라우저 창 표시 확인 필요");
            sessionNotice = new SessionNotice("브라우저 창 표시 확인 필요", exception.Message);
        }
        catch (OperationCanceledException)
        {
            ShowSourceWindowMaximized();
            AppLogger.Info("Workflow", $"{taskKind}: 사용자가 취소했거나 전체 제한 시간을 넘었습니다.");
            SetStatus("업무 화면 이동이 취소되었거나 시간이 초과되었습니다.");
        }
        catch (PortalSessionExpiredException exception)
        {
            _pendingTaskKind = taskKind;
            _pendingTaskSystemName = exception.SystemName;
            if (_confirmedExpiredSystems.Add(exception.SystemName) && exception.SystemName == "K-에듀파인")
                ResetNotificationObservations();
            if (exception.SystemName == "나이스") { CancelFieldTripReportReadForExpiredSession(); CancelAbsenceReportReadForExpiredSession(); CancelNiceApprovalReadForExpiredSession(); }
            ShowSourceWindowMaximized();
            SetStatus($"{exception.SystemName} 재로그인 필요 · {PortalTaskCatalog.GetName(taskKind)} 요청 대기 중");
            AppLogger.Info("Workflow", $"{taskKind}: 전체 브라우저 연결을 유지하고 {exception.SystemName} 재로그인 확인을 기다립니다.");
            sessionNotice = new SessionNotice(
                $"{exception.SystemName} 재로그인 필요",
                exception.Message + "\r\n\r\n"
                + $"{exception.SystemName}에 다시 로그인하면 다음 점검에서 복구를 확인한 뒤 {PortalTaskCatalog.GetName(taskKind)} 요청을 한 번만 이어서 실행합니다.",
                IsSessionStatus: true);
        }
        catch (Exception exception)
        {
            AppLogger.Error("Application", "업무 화면 이동 실패", exception);
            ShowSourceWindowMaximized();
            SetStatus($"이동 실패: {exception.Message}");
            sessionNotice = new SessionNotice("업무 화면 이동 실패", exception.Message);
        }
        finally
        {
            _workflowCancellationSource.Dispose();
            _workflowCancellationSource = null;
            _workflowRunning = false;
            if (gateAcquired)
            {
                _portalOperationGate.Release();
            }
            if (!_isClosing && !IsDisposed && !Disposing)
            {
                UpdateConnectionControls();
                _ = RefreshApprovalBadgeAsync();
                // Student-management navigation already awaits its explicit query.
                // Let the ten-minute monitor perform the next automatic report read.
            }
        }

        // Auto-hide resumption and control updates must not steal the browser back.
        autoHidePause?.Dispose();
        if (presentedBrowser is not null && sessionNotice is null && !_isClosing)
        {
            if (BrowserForeground.ReadForegroundBrowserWindow(presentationPort) != presentedBrowser.ForegroundWindow)
            {
                SetStatus("브라우저 창 표시 확인 필요");
                sessionNotice = new SessionNotice("브라우저 창 표시 확인 필요",
                    "브라우저 창이 앞으로 표시되지 않았습니다. 열린 창을 확인한 뒤 다시 눌러 주세요.");
                AppLogger.Info("BrowserFocus", "업무 정리 후 전면 확인 실패; 성공으로 처리하지 않습니다.");
            }
            else
            {
                completed = true;
                SetStatus(presentedBrowser.Message);
                AppLogger.Info("BrowserFocus", "업무 정리 후 대상 브라우저 전면 표시를 최종 확인했습니다.");
            }
        }

        if (sessionNotice is not null)
        {
            ShowSessionNotice(sessionNotice.Title, sessionNotice.Message, sessionNotice.IsSessionStatus);
        }
        return completed;
    }

    private async Task CheckPortalSessionsInBackgroundAsync()
    {
        if (_portalSessionCheckRunning || _workflowRunning || _devToolsPort is null || _sourceWindow == IntPtr.Zero)
        {
            return;
        }

        if (!await _portalOperationGate.WaitAsync(0))
        {
            return;
        }

        var checkGeneration = _connectionGeneration;
        var checkPort = _devToolsPort.Value;
        var checkWindow = _sourceWindow;
        _portalSessionCheckRunning = true;
        UpdateConnectionControls();
        SessionNotice? sessionNotice = null;
        PortalTaskKind? taskToResume = null;
        var maximizeBrowser = false;
        var closeRecoveredSessionNotice = false;
        var refreshFieldTripReports = false;
        CancellationTokenSource? checkCancellationSource = null;
        try
        {
            checkCancellationSource = new CancellationTokenSource();
            _sessionCheckCancellationSource = checkCancellationSource;
            var controller = new PortalWorkflowController(
                checkPort,
                EducationOfficeCatalog.GetByCode(AppPreferences.GetEducationOfficeCode()),
                _ => { });
            var results = await controller.ExtendExpiringSessionsAsync(checkCancellationSource.Token);
            if (checkGeneration != _connectionGeneration
                || checkPort != _devToolsPort
                || checkWindow != _sourceWindow)
            {
                AppLogger.Info("SessionRefresh", "이전 브라우저 연결에서 도착한 세션 점검 결과를 폐기했습니다.");
                return;
            }

            var now = DateTimeOffset.Now;
            foreach (var result in results)
            {
                if (result.State == SessionSystemState.Healthy)
                {
                    _lastSessionSuccessAt[result.SystemName] = now;
                    if (result.SystemName == "나이스" && _confirmedExpiredSystems.Contains(result.SystemName))
                        refreshFieldTripReports = true;
                    _confirmedExpiredSystems.Remove(result.SystemName);
                    _notifiedExpiredSystems.Remove(result.SystemName);
                    _notifiedRecoverySystems.Remove(result.SystemName);
                }
                else if (result.State == SessionSystemState.Expired)
                {
                    if (_confirmedExpiredSystems.Add(result.SystemName) && result.SystemName == "K-에듀파인")
                        ResetNotificationObservations();
                    if (result.SystemName == "K-에듀파인")
                        SetApprovalBadge(null, "K-에듀파인 재로그인 후 건수를 확인합니다.");
                    if (result.SystemName == "나이스") { CancelFieldTripReportReadForExpiredSession(); CancelAbsenceReportReadForExpiredSession(); CancelNiceApprovalReadForExpiredSession(); }
                }
            }

            var expired = results.Where(result => result.State == SessionSystemState.Expired).ToArray();
            var failed = results.Where(result => result.State == SessionSystemState.Failed).ToArray();
            var newlyExpired = expired
                .Where(result => _notifiedExpiredSystems.Add(result.SystemName))
                .ToArray();
            var recoveryRequired = failed
                .Where(result => (result.RequiresAttention || result.Message.Contains("종료를 확인할 수 없습니다.", StringComparison.Ordinal))
                    && _notifiedRecoverySystems.Add(result.SystemName))
                .ToArray();
            if (newlyExpired.Length > 0)
            {
                maximizeBrowser = true;
                var noticeSystems = newlyExpired.Concat(recoveryRequired).ToArray();
                sessionNotice = new SessionNotice(
                    $"{string.Join("·", noticeSystems.Select(result => result.SystemName))} {(recoveryRequired.Length > 0 ? "확인 필요" : "재로그인 필요")}",
                    string.Join("\r\n", noticeSystems.Select(result => result.Message)),
                    IsSessionStatus: true);
            }
            else if (recoveryRequired.Length > 0)
            {
                sessionNotice = new SessionNotice(
                    $"{string.Join("·", recoveryRequired.Select(result => result.SystemName))} 확인 필요",
                    string.Join("\r\n", recoveryRequired.Select(result => result.Message)),
                    IsSessionStatus: true);
            }

            if (_confirmedExpiredSystems.Count > 0)
            {
                SetConnectionStatus($"{string.Join("·", _confirmedExpiredSystems)} 재로그인 필요");
            }
            else if (failed.Length > 0)
            {
                SetConnectionStatus($"{string.Join("·", failed.Select(result => result.SystemName))} 확인 실패");
            }
            else
            {
                SetConnectionStatus($"{_connectedProcessName ?? "브라우저"} 연결됨");
            }
            closeRecoveredSessionNotice = _sessionNoticeIsSessionStatus
                && _confirmedExpiredSystems.Count == 0
                && _notifiedRecoverySystems.Count == 0
                && recoveryRequired.Length == 0
                && failed.All(result => !result.RequiresAttention
                    && !result.Message.Contains("종료를 확인할 수 없습니다.", StringComparison.Ordinal));

            if (_pendingTaskKind is { } pendingTask
                && _pendingTaskSystemName is { } pendingSystem
                && results.Any(result => string.Equals(result.SystemName, pendingSystem, StringComparison.Ordinal)
                    && result.State == SessionSystemState.Healthy))
            {
                _pendingTaskKind = null;
                _pendingTaskSystemName = null;
                taskToResume = pendingTask;
                AppLogger.Info(
                    "Workflow",
                    $"{pendingSystem}의 실제 세션 복구를 확인해 대기 중인 {PortalTaskCatalog.GetName(pendingTask)} 요청을 한 번 재개합니다.");
            }
        }
        catch (OperationCanceledException)
        {
            AppLogger.Info("SessionRefresh", "세션 자동 연장 확인이 취소되었거나 제한 시간을 넘었습니다.");
        }
        catch (Exception exception)
        {
            AppLogger.Error("SessionRefresh", "세션 자동 연장 확인 실패", exception);
        }
        finally
        {
            if (ReferenceEquals(_sessionCheckCancellationSource, checkCancellationSource))
            {
                _sessionCheckCancellationSource = null;
            }
            checkCancellationSource?.Dispose();
            _portalSessionCheckRunning = false;
            _portalOperationGate.Release();
            if (!_isClosing && !IsDisposed && !Disposing)
            {
                UpdateConnectionControls();
            }
        }

        if (maximizeBrowser)
        {
            ShowSourceWindowMaximized();
        }
        if (sessionNotice is not null)
        {
            ShowSessionNotice(sessionNotice.Title, sessionNotice.Message, sessionNotice.IsSessionStatus);
        }
        else if (closeRecoveredSessionNotice && _sessionNoticeForm is { IsDisposed: false } recoveredNotice)
        {
            recoveredNotice.Close();
        }
        if (taskToResume is { } pendingTaskToResume
            && !_isClosing && !IsDisposed && !Disposing && IsBrowserConnected())
        {
            BeginInvoke(() => _ = RunWorkflowAsync(pendingTaskToResume));
        }
        else if (refreshFieldTripReports && !_isClosing && !IsDisposed && !Disposing)
        {
            _ = RefreshFieldTripReportsAsync();
            _ = RefreshAbsenceReportsAsync();
            _ = RefreshNiceApprovalsAsync();
        }
    }

    private void ShowSessionNotice(string title, string message, bool sessionStatus = false)
    {
        if (_isClosing || IsDisposed || Disposing)
        {
            return;
        }

        if (_sessionNoticeForm is { IsDisposed: false } existing
            && _sessionNoticeLabel is not null)
        {
            existing.Text = title;
            _sessionNoticeLabel.Text = message;
            _sessionNoticeIsSessionStatus = sessionStatus;
            if (!existing.Visible)
            {
                existing.Show(this);
            }
            existing.BringToFront();
            return;
        }

        var notice = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.Manual,
            FormBorderStyle = FormBorderStyle.FixedToolWindow,
            ShowInTaskbar = false,
            TopMost = TopMost,
            ClientSize = new Size(440, 150),
            MinimizeBox = false,
            MaximizeBox = false,
        };
        var workingArea = Screen.FromControl(this).WorkingArea;
        notice.Location = new Point(
            Math.Max(workingArea.Left, workingArea.Right - notice.Width - 18),
            Math.Max(workingArea.Top, workingArea.Bottom - notice.Height - Height - 28));

        var label = new Label
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16, 14, 16, 8),
            Text = message,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        var closeButton = new Button
        {
            Dock = DockStyle.Bottom,
            Height = 34,
            Text = "확인",
        };
        closeButton.Click += (_, _) => notice.Close();
        notice.Controls.Add(label);
        notice.Controls.Add(closeButton);
        notice.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_sessionNoticeForm, notice))
            {
                _sessionNoticeForm = null;
                _sessionNoticeLabel = null;
                _sessionNoticeIsSessionStatus = false;
            }
        };
        _sessionNoticeForm = notice;
        _sessionNoticeLabel = label;
        _sessionNoticeIsSessionStatus = sessionStatus;
        notice.Show(this);
    }

    private sealed record SessionNotice(string Title, string Message, bool IsSessionStatus = false);

    private void RestoreSourceWindow()
    {
        if (_sourceWindow == IntPtr.Zero || !NativeMethods.IsWindow(_sourceWindow))
        {
            SetConnectionStatus("연결 안 됨");
            return;
        }

        ShowSourceWindowMaximized();
        SetConnectionStatus($"연결됨 · {_connectedProcessName ?? "브라우저"}");
    }

    private void MakeSourceWindowTransparent()
    {
        if (_sourceWindow == IntPtr.Zero || !NativeMethods.IsWindow(_sourceWindow))
        {
            return;
        }

        if (!_sourceTransparent)
        {
            _sourceExtendedStyle = NativeMethods.GetWindowLong(_sourceWindow, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLong(
                _sourceWindow,
                NativeMethods.GWL_EXSTYLE,
                _sourceExtendedStyle | NativeMethods.WS_EX_LAYERED);
            if (!NativeMethods.SetLayeredWindowAttributes(
                    _sourceWindow,
                    0,
                    0,
                    NativeMethods.LWA_ALPHA))
            {
                NativeMethods.SetWindowLong(_sourceWindow, NativeMethods.GWL_EXSTYLE, _sourceExtendedStyle);
                throw new InvalidOperationException("브라우저 작업 화면을 숨기지 못했습니다.");
            }

            _sourceTransparent = true;
        }

        NativeMethods.ShowWindowAsync(_sourceWindow, NativeMethods.SW_MAXIMIZE);
    }

    private void ShowSourceWindowMaximized()
    {
        if (_sourceWindow == IntPtr.Zero || !NativeMethods.IsWindow(_sourceWindow))
        {
            return;
        }

        NativeMethods.ShowWindowAsync(_sourceWindow, NativeMethods.SW_MAXIMIZE);
        RestoreSourceWindowOpacity();
        NativeMethods.SetForegroundWindow(_sourceWindow);
    }

    private void MinimizeSourceWindow()
    {
        if (_sourceWindow == IntPtr.Zero || !NativeMethods.IsWindow(_sourceWindow))
        {
            return;
        }

        NativeMethods.ShowWindowAsync(_sourceWindow, NativeMethods.SW_MINIMIZE);
        RestoreSourceWindowOpacity();
    }

    private void RestoreSourceWindowOpacity()
    {
        if (!_sourceTransparent || _sourceWindow == IntPtr.Zero || !NativeMethods.IsWindow(_sourceWindow))
        {
            return;
        }

        NativeMethods.SetLayeredWindowAttributes(_sourceWindow, 0, 255, NativeMethods.LWA_ALPHA);
        NativeMethods.SetWindowLong(_sourceWindow, NativeMethods.GWL_EXSTYLE, _sourceExtendedStyle);
        _sourceTransparent = false;
    }

    private void DisconnectBrowser()
    {
        CloseApprovalMenu();
        _connectionGeneration++;
        _settingsEducationDataOpen?.Cancel();
        _workflowCancellationSource?.Cancel();
        _sessionCheckCancellationSource?.Cancel();
        _portalSessionTimer.Stop();
        StopApprovalMonitoring();
        StopFieldTripReportMonitoring();
        StopAbsenceReportMonitoring();
        StopNiceApprovalMonitoring();
        StopEducationDataApprovalMonitoring();
        RestoreSourceWindowOpacity();
        _sourceTransparent = false;
        _sourceWindow = IntPtr.Zero;
        _connectedProcessName = null;
        _devToolsPort = null;
        _connectedEducationOfficeCode = null;
        _notifiedExpiredSystems.Clear();
        _notifiedRecoverySystems.Clear();
        _confirmedExpiredSystems.Clear();
        _lastSessionSuccessAt.Clear();
        if (!_isClosing && !IsDisposed && !Disposing)
        {
            UpdateConnectionControls();
            SetConnectionStatus("연결 안 됨");
        }
    }

    private void CheckSourceWindow()
    {
        if (_approvalBadgeReadAt is { } readAt && DateTimeOffset.UtcNow - readAt > TimeSpan.FromMinutes(2))
            SetApprovalBadge(null, "최근 결재대기 건수를 확인하지 못했습니다.");
        if (_sourceWindow == IntPtr.Zero)
        {
            return;
        }

        if (!NativeMethods.IsWindow(_sourceWindow))
        {
            _connectionGeneration++;
            _settingsEducationDataOpen?.Cancel();
            StopApprovalMonitoring();
            StopFieldTripReportMonitoring();
            StopAbsenceReportMonitoring();
            StopNiceApprovalMonitoring();
            StopEducationDataApprovalMonitoring();
            _sessionCheckCancellationSource?.Cancel();
            _portalSessionTimer.Stop();
            _sourceWindow = IntPtr.Zero;
            _sourceTransparent = false;
            _connectedProcessName = null;
            _devToolsPort = null;
            _connectedEducationOfficeCode = null;
            UpdateConnectionControls();
            SetConnectionStatus("연결 끊김");
        }
    }

    private void UpdateConnectionControls()
    {
        var connected = _sourceWindow != IntPtr.Zero;
        var operationRunning = _workflowRunning;
        if (!connected || _devToolsPort is null || operationRunning) CloseApprovalMenu();
        _connectButton.Visible = true;
        _connectButton.Text = connected ? "연결 해제" : "연결";
        _connectButton.AccessibleName = connected ? "브라우저 연결 해제" : "브라우저 연결";
        _connectButton.BackColor = connected ? Color.FromArgb(255, 239, 241) : Color.FromArgb(45, 162, 126);
        _connectButton.ForeColor = connected ? Color.FromArgb(160, 70, 82) : Color.White;
        _connectButton.Enabled = !operationRunning;
        _launchBrowserButton.Enabled = !operationRunning;
        _refreshButton.Enabled = !operationRunning;
        _browserWindows.Enabled = !connected && !operationRunning;
        _settingsButton.Enabled = !operationRunning;
        _notificationsButton.Enabled = !operationRunning;
        _closeButton.Enabled = !operationRunning;
        foreach (var taskButton in _taskButtons)
        {
            taskButton.Enabled = connected && _devToolsPort is not null && !operationRunning;
        }
        RefreshNotificationSourceStatus();
    }

    private void SetConnectionStatus(string status)
    {
        SetStatus(status);
    }

    private void SetStatus(string message)
    {
        _statusLabel.Text = message;
        _statusTip.SetToolTip(_statusLabel, message);
        _statusTip.SetToolTip(_brandLabel, $"원클릭 업무포털\n{message}");
        _brandLabel.AccessibleDescription = message;
    }
}

internal sealed class BrowserWindowItem
{
    public BrowserWindowItem(IntPtr handle, string processName, string title)
    {
        Handle = handle;
        ProcessName = processName;
        Title = title;
    }

    public IntPtr Handle { get; }
    public string ProcessName { get; }
    public string Title { get; }
    public string DisplayName => ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase) ? "Edge" : "Chrome";

    public override string ToString() => $"{DisplayName} · {Title}";
}

internal static class BrowserWindowFinder
{
    private static readonly HashSet<string> SupportedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "msedge",
    };

    public static List<BrowserWindowItem> FindVisibleBrowserWindows()
    {
        return FindVisibleWindows(SupportedProcesses);
    }

    public static List<BrowserWindowItem> FindVisibleWindowsByProcess(string processName)
    {
        return FindVisibleWindows(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { processName });
    }

    private static List<BrowserWindowItem> FindVisibleWindows(IReadOnlySet<string> processNames)
    {
        var windows = new List<BrowserWindowItem>();
        NativeMethods.EnumWindows((handle, _) =>
        {
            if (!NativeMethods.IsWindowVisible(handle) || NativeMethods.GetWindow(handle, NativeMethods.GW_OWNER) != IntPtr.Zero)
            {
                return true;
            }

            var title = NativeMethods.GetWindowTitle(handle);
            if (string.IsNullOrWhiteSpace(title))
            {
                return true;
            }

            NativeMethods.GetWindowThreadProcessId(handle, out var processId);
            try
            {
                using var process = Process.GetProcessById((int)processId);
                if (!processNames.Contains(process.ProcessName))
                {
                    return true;
                }

                windows.Add(new BrowserWindowItem(handle, process.ProcessName, title));
            }
            catch (ArgumentException)
            {
                // The process may disappear while EnumWindows is walking the window list.
            }

            return true;
        }, IntPtr.Zero);

        return windows
            .OrderBy(window => GetBrowserWindowPriority(window))
            .ThenBy(window => window.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(window => window.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static int GetBrowserWindowPriority(BrowserWindowItem window)
    {
        return window.Title.Contains("업무포털", StringComparison.OrdinalIgnoreCase)
            || window.Title.Contains("나이스", StringComparison.OrdinalIgnoreCase)
            || window.Title.Contains("에듀파인", StringComparison.OrdinalIgnoreCase)
            ? 0
            : 1;
    }
}

internal static class NativeMethods
{
    public const int SW_HIDE = 0;
    public const int SW_MINIMIZE = 6;
    public const int SW_MAXIMIZE = 3;
    public const int SW_RESTORE = 9;
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_LAYERED = 0x00080000;
    public const uint LWA_ALPHA = 0x00000002;
    public const uint GW_OWNER = 4;
    public const uint WM_NCLBUTTONDOWN = 0x00A1;
    public static readonly IntPtr HTCAPTION = new(2);

    public delegate bool EnumWindowsProc(IntPtr handle, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr handle);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindow(IntPtr handle, uint command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ShowWindowAsync(IntPtr handle, int command);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowLong(IntPtr handle, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetLayeredWindowAttributes(IntPtr handle, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    public static string GetWindowTitle(IntPtr handle)
    {
        var length = GetWindowTextLength(handle);
        if (length == 0)
        {
            return string.Empty;
        }

        var text = new StringBuilder(length + 1);
        GetWindowText(handle, text, text.Capacity);
        return text.ToString();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextLength(IntPtr handle);

}
