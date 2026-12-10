namespace BrowserThumbnailPrototype;

internal sealed class SettingsForm : Form
{
    private const string EducationDataDefaultHint = "연결 중이면 바로 열고, 미연결 시 다음 연결 때 엽니다.";
    private readonly CheckBox _windowsStartupCheckBox = new();
    private readonly CheckBox _portalAutoRefreshCheckBox = new();
    private readonly CheckBox _educationDataNotificationsCheckBox = new();
    private readonly Label _educationDataHint = new();
    private readonly Dictionary<string, bool> _educationDataChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly CheckBox _usageTelemetryCheckBox = new();
    private readonly CheckBox _alwaysOnTopCheckBox = new();
    private readonly CheckBox _niceApprovalMenuCheckBox = new();
    private readonly ComboBox _educationOfficeComboBox = new();
    private readonly ComboBox _loginBrowserComboBox = new();
    private readonly RadioButton _topDockRadioButton = new();
    private readonly RadioButton _floatingWindowRadioButton = new();
    private readonly DisplayModePreview _topDockPreview = new(PortalDisplayMode.TopDock);
    private readonly DisplayModePreview _floatingWindowPreview = new(PortalDisplayMode.FloatingWindow);
    private readonly TrackBar _opacityTrackBar = new();
    private readonly Label _opacityValueLabel = new();
    private readonly Label _activeUsersLabel = new();
    public event EventHandler? WindowOpacityPreviewChanged;
    public event EventHandler? EducationDataOpenRequested;

    public SettingsForm(
        bool windowsStartupEnabled,
        bool portalAutoRefreshEnabled,
        bool usageTelemetryEnabled,
        bool alwaysOnTopEnabled,
        string educationOfficeCode,
        int windowOpacityPercent,
        PortalDisplayMode displayMode,
        PortalBrowser loginBrowser = PortalBrowser.Edge,
        bool niceApprovalMenuEnabled = false,
        Func<string, bool>? readEducationDataPreference = null)
    {
        Text = "설정";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Color.White;
        ForeColor = Color.FromArgb(34, 40, 50);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("맑은 고딕", 9F);

        var title = new Label
        {
            Text = "설정",
            Font = new Font("맑은 고딕", 15F, FontStyle.Bold),
            ForeColor = Color.FromArgb(42, 106, 190),
            AutoSize = true,
            Location = new Point(24, 20),
        };
        Controls.Add(title);

        var subtitle = new Label
        {
            Text = "원클릭업무포털의 실행 환경을 관리합니다.",
            ForeColor = Color.FromArgb(92, 102, 116),
            AutoSize = true,
            Location = new Point(26, 51),
        };
        Controls.Add(subtitle);

        var optionsPanel = new Panel
        {
            Location = new Point(24, 82),
            Size = new Size(362, 500),
            BackColor = Color.FromArgb(245, 247, 250),
        };
        Controls.Add(optionsPanel);

        var educationOfficeLabel = new Label
        {
            Text = "소속 교육청",
            AutoSize = true,
            Location = new Point(16, 15),
            ForeColor = Color.FromArgb(45, 52, 64),
            BackColor = Color.Transparent,
        };
        optionsPanel.Controls.Add(educationOfficeLabel);

        _educationOfficeComboBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _educationOfficeComboBox.Location = new Point(106, 11);
        _educationOfficeComboBox.Size = new Size(230, 25);
        _educationOfficeComboBox.DisplayMember = nameof(EducationOffice.Name);
        foreach (var educationOffice in EducationOfficeCatalog.All)
        {
            _educationOfficeComboBox.Items.Add(educationOffice);
        }
        _educationOfficeComboBox.SelectedItem = EducationOfficeCatalog.GetByCode(educationOfficeCode);
        optionsPanel.Controls.Add(_educationOfficeComboBox);

        var loginBrowserLabel = new Label
        {
            Text = "로그인 브라우저",
            AutoSize = true,
            Location = new Point(16, 49),
            BackColor = Color.Transparent,
        };
        optionsPanel.Controls.Add(loginBrowserLabel);
        _loginBrowserComboBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _loginBrowserComboBox.AccessibleName = "로그인 브라우저";
        _loginBrowserComboBox.Location = new Point(130, 45);
        _loginBrowserComboBox.Size = new Size(206, 25);
        _loginBrowserComboBox.Items.AddRange(new object[] { "Edge", "Chrome" });
        _loginBrowserComboBox.SelectedIndex = loginBrowser == PortalBrowser.Chrome ? 1 : 0;
        optionsPanel.Controls.Add(_loginBrowserComboBox);

        _educationDataNotificationsCheckBox.AutoSize = true;
        _educationDataNotificationsCheckBox.Location = new Point(16, 78);
        _educationDataNotificationsCheckBox.BackColor = Color.Transparent;
        _educationDataHint.AutoSize = true;
        _educationDataHint.MaximumSize = new Size(320, 0);
        _educationDataHint.Location = new Point(16, 102);
        _educationDataHint.ForeColor = Color.FromArgb(92, 102, 116);
        optionsPanel.Controls.Add(_educationDataNotificationsCheckBox);
        optionsPanel.Controls.Add(_educationDataHint);

        void UpdateEducationDataOption()
        {
            var office = (EducationOffice)_educationOfficeComboBox.SelectedItem!;
            _educationDataNotificationsCheckBox.Text = $"교데통 알림 받기 ({office.Name})";
            _educationDataNotificationsCheckBox.Enabled = office.SupportsEducationDataNotifications;
            _educationDataNotificationsCheckBox.Checked = office.SupportsEducationDataNotifications &&
                (_educationDataChanges.TryGetValue(office.Code, out var enabled)
                    ? enabled : readEducationDataPreference?.Invoke(office.Code) == true);
            SetEducationDataHint(EducationDataDefaultHint);
        }
        _educationDataNotificationsCheckBox.Click += (_, _) =>
        {
            _educationDataChanges[EducationOfficeCode] = _educationDataNotificationsCheckBox.Checked;
            if (_educationDataNotificationsCheckBox.Checked)
                EducationDataOpenRequested?.Invoke(this, EventArgs.Empty);
            else
                SetEducationDataHint(EducationDataDefaultHint);
        };
        _educationOfficeComboBox.SelectedIndexChanged += (_, _) => UpdateEducationDataOption();
        UpdateEducationDataOption();

        var displayModeLabel = new Label
        {
            Text = "표시 방식",
            AutoSize = true,
            Location = new Point(16, 157),
            BackColor = Color.Transparent,
        };
        optionsPanel.Controls.Add(displayModeLabel);
        var displayModeChoices = new Panel
        {
            Location = new Point(16, 182),
            Size = new Size(330, 140),
            BackColor = Color.Transparent,
            AccessibleName = "프로그램 표시 방식",
            AccessibleRole = AccessibleRole.Grouping,
        };
        displayModeChoices.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var x = e.X * 330f / displayModeChoices.Width;
            if (x > 160 && x < 170) return;
            var radio = x <= 160 ? _topDockRadioButton : _floatingWindowRadioButton;
            radio.Checked = true;
            radio.Focus();
        };
        displayModeChoices.Paint += (_, e) =>
        {
            var state = e.Graphics.Save();
            e.Graphics.ScaleTransform(displayModeChoices.Width / 330f, displayModeChoices.Height / 140f);
            DisplayModePreview.DrawCard(e.Graphics, new RectangleF(1, 1, 158, 138), _topDockPreview.Selected);
            DisplayModePreview.DrawCard(e.Graphics, new RectangleF(171, 1, 158, 138), _floatingWindowPreview.Selected);
            e.Graphics.Restore(state);
        };
        optionsPanel.Controls.Add(displayModeChoices);
        AddDisplayModeChoice(displayModeChoices, _topDockPreview, _topDockRadioButton,
            0, "상단에 숨기기", "손잡이를 눌러 펼칩니다");
        AddDisplayModeChoice(displayModeChoices, _floatingWindowPreview, _floatingWindowRadioButton,
            170, "별도 창으로 띄우기", "창을 자유롭게 이동합니다");
        _topDockRadioButton.CheckedChanged += (_, _) => UpdateDisplayModeSelection();
        _floatingWindowRadioButton.CheckedChanged += (_, _) => UpdateDisplayModeSelection();
        _topDockRadioButton.Checked = displayMode == PortalDisplayMode.TopDock;
        _floatingWindowRadioButton.Checked = displayMode == PortalDisplayMode.FloatingWindow;

        _windowsStartupCheckBox.Text = "Windows 시작 시 자동 실행";
        _windowsStartupCheckBox.Checked = windowsStartupEnabled;
        _windowsStartupCheckBox.AutoSize = true;
        _windowsStartupCheckBox.Location = new Point(16, 333);
        _windowsStartupCheckBox.ForeColor = Color.FromArgb(45, 52, 64);
        _windowsStartupCheckBox.BackColor = Color.Transparent;
        optionsPanel.Controls.Add(_windowsStartupCheckBox);

        _portalAutoRefreshCheckBox.Text = "나이스·K-에듀파인 세션 자동 연장";
        _portalAutoRefreshCheckBox.Checked = portalAutoRefreshEnabled;
        _portalAutoRefreshCheckBox.AutoSize = true;
        _portalAutoRefreshCheckBox.Location = new Point(16, 361);
        _portalAutoRefreshCheckBox.ForeColor = Color.FromArgb(45, 52, 64);
        _portalAutoRefreshCheckBox.BackColor = Color.Transparent;
        optionsPanel.Controls.Add(_portalAutoRefreshCheckBox);

        _usageTelemetryCheckBox.Text = "익명 사용 통계 전송(설치 수·버전만)";
        _usageTelemetryCheckBox.Checked = usageTelemetryEnabled;
        _usageTelemetryCheckBox.AutoSize = true;
        _usageTelemetryCheckBox.Location = new Point(16, 389);
        _usageTelemetryCheckBox.ForeColor = Color.FromArgb(45, 52, 64);
        _usageTelemetryCheckBox.BackColor = Color.Transparent;
        optionsPanel.Controls.Add(_usageTelemetryCheckBox);

        _alwaysOnTopCheckBox.Text = "프로그램을 항상 위에 표시";
        _alwaysOnTopCheckBox.Checked = alwaysOnTopEnabled;
        _alwaysOnTopCheckBox.AutoSize = true;
        _alwaysOnTopCheckBox.Location = new Point(16, 417);
        _alwaysOnTopCheckBox.ForeColor = Color.FromArgb(45, 52, 64);
        _alwaysOnTopCheckBox.BackColor = Color.Transparent;
        optionsPanel.Controls.Add(_alwaysOnTopCheckBox);

        _niceApprovalMenuCheckBox.Text = "나이스 결재 선택 메뉴 사용";
        _niceApprovalMenuCheckBox.AccessibleName = _niceApprovalMenuCheckBox.Text;
        _niceApprovalMenuCheckBox.AccessibleDescription = "결재 버튼에서 에듀파인·나이스를 선택합니다.";
        _niceApprovalMenuCheckBox.Checked = niceApprovalMenuEnabled;
        _niceApprovalMenuCheckBox.AutoSize = true;
        _niceApprovalMenuCheckBox.Location = new Point(16, 445);
        _niceApprovalMenuCheckBox.ForeColor = Color.FromArgb(45, 52, 64);
        _niceApprovalMenuCheckBox.BackColor = Color.Transparent;
        optionsPanel.Controls.Add(_niceApprovalMenuCheckBox);
        optionsPanel.Controls.Add(new Label
        {
            Text = _niceApprovalMenuCheckBox.AccessibleDescription,
            Location = new Point(34, 470),
            Size = new Size(312, 20),
            Font = new Font("맑은 고딕", 8F),
            ForeColor = Color.FromArgb(92, 102, 116),
            BackColor = Color.Transparent,
        });

        var opacityTitle = new Label
        {
            Text = "배경 불투명도 · 실시간 미리보기",
            AutoSize = true,
            Location = new Point(25, 440),
            ForeColor = Color.FromArgb(45, 52, 64),
        };
        Controls.Add(opacityTitle);

        _opacityTrackBar.Minimum = 0;
        _opacityTrackBar.Maximum = 100;
        _opacityTrackBar.TickFrequency = 25;
        _opacityTrackBar.Value = Math.Clamp(windowOpacityPercent, 0, 100);
        _opacityTrackBar.AccessibleName = "배경 불투명도";
        _opacityTrackBar.AccessibleDescription = "움직이면 배경에 바로 반영됩니다. 0%는 배경 완전 투명, 100%는 배경 불투명. 버튼과 글자는 항상 선명하게 유지합니다. 취소하면 원래 값으로 돌아갑니다.";
        _opacityTrackBar.Location = new Point(22, 462);
        _opacityTrackBar.Size = new Size(300, 40);
        _opacityTrackBar.BackColor = Color.White;
        _opacityTrackBar.ValueChanged += (_, _) =>
        {
            UpdateOpacityLabel();
            WindowOpacityPreviewChanged?.Invoke(this, EventArgs.Empty);
        };
        Controls.Add(_opacityTrackBar);

        _opacityValueLabel.AutoSize = false;
        _opacityValueLabel.TextAlign = ContentAlignment.MiddleRight;
        _opacityValueLabel.Size = new Size(50, 24);
        _opacityValueLabel.Location = new Point(330, 467);
        _opacityValueLabel.ForeColor = Color.FromArgb(42, 106, 190);
        Controls.Add(_opacityValueLabel);
        UpdateOpacityLabel();

        var infoPanel = new Panel
        {
            Location = new Point(24, 505),
            Size = new Size(362, 63),
            BackColor = Color.Transparent,
        };
        Controls.Add(infoPanel);

        var versionLabel = new Label
        {
            Text = $"원클릭업무포털 · v{GetDisplayVersion()}",
            AutoSize = true,
            Location = new Point(0, 0),
            ForeColor = Color.FromArgb(92, 102, 116),
        };
        infoPanel.Controls.Add(versionLabel);

        var updateNotesLink = new LinkLabel
        {
            Text = "업데이트 내용 보기",
            Location = new Point(240, 0),
            AutoSize = true,
            LinkColor = Color.FromArgb(49, 124, 213),
        };
        updateNotesLink.LinkClicked += (_, _) => UpdateAnnouncement.Show(this, force: true, showSettingsButton: false);
        infoPanel.Controls.Add(updateNotesLink);

        _activeUsersLabel.Text = "현재 사용자 수를 확인하는 중입니다…";
        _activeUsersLabel.AutoSize = true;
        _activeUsersLabel.Location = new Point(0, 21);
        _activeUsersLabel.ForeColor = Color.FromArgb(42, 106, 190);
        infoPanel.Controls.Add(_activeUsersLabel);

        var copyrightLabel = new Label
        {
            Text = "© 2026 온영범 · 청완초등학교",
            AutoSize = true,
            Location = new Point(0, 42),
            ForeColor = Color.FromArgb(130, 138, 150),
        };
        infoPanel.Controls.Add(copyrightLabel);

        var cancelButton = new Button();
        StyleButton(cancelButton, "취소", 78, Color.FromArgb(241, 244, 248), Color.FromArgb(74, 84, 100));
        cancelButton.Location = new Point(221, 573);
        cancelButton.DialogResult = DialogResult.Cancel;
        Controls.Add(cancelButton);

        var saveButton = new Button();
        StyleButton(saveButton, "저장", 78, Color.FromArgb(49, 124, 213), Color.White);
        saveButton.Location = new Point(308, 573);
        saveButton.DialogResult = DialogResult.OK;
        Controls.Add(saveButton);

        foreach (Control control in Controls)
            if (control.Top >= 440) control.Top += 160;
        ClientSize = new Size(410, saveButton.Bottom + 6);
        AutoScroll = true;

        AcceptButton = saveButton;
        CancelButton = cancelButton;
        UpdateDisplayModeSelection();
        // 고배율 화면에서 설정창의 고정 배치와 글자가 함께 확대되도록 디자인 기준을 지정합니다.
        AutoScaleDimensions = new SizeF(96F, 96F);
        Shown += async (_, _) => await UpdateActiveUsersAsync();
    }

    public bool WindowsStartupEnabled => _windowsStartupCheckBox.Checked;

    public bool PortalAutoRefreshEnabled => _portalAutoRefreshCheckBox.Checked;

    public IReadOnlyDictionary<string, bool> EducationDataChanges => _educationDataChanges;

    public bool EducationDataNotificationsEnabled => _educationDataNotificationsCheckBox.Checked;

    public void SetEducationDataHint(string message)
    {
        _educationDataHint.Text = message + "\n저장하면 새 승인 요청과 처리 결과 변경을 알립니다.";
        _educationDataNotificationsCheckBox.AccessibleDescription = _educationDataHint.Text;
    }

    public bool UsageTelemetryEnabled => _usageTelemetryCheckBox.Checked;

    public bool AlwaysOnTopEnabled => _alwaysOnTopCheckBox.Checked;

    public bool NiceApprovalMenuEnabled => _niceApprovalMenuCheckBox.Checked;

    public PortalBrowser LoginBrowser => _loginBrowserComboBox.SelectedIndex == 1 ? PortalBrowser.Chrome : PortalBrowser.Edge;

    public PortalDisplayMode DisplayMode => _floatingWindowRadioButton.Checked
        ? PortalDisplayMode.FloatingWindow : PortalDisplayMode.TopDock;

    private static void AddDisplayModeChoice(Panel parent, DisplayModePreview preview,
        RadioButton radioButton, int left, string title, string description)
    {
        preview.Location = new Point(left + 3, 4);
        preview.Size = new Size(154, 88);
        preview.AccessibleName = $"{title} 미리보기";
        preview.Click += (_, _) => { radioButton.Checked = true; radioButton.Focus(); };
        parent.Controls.Add(preview);

        // Both radio buttons share a parent for native exclusivity and arrow-key navigation.
        radioButton.Location = new Point(left + 12, 96);
        radioButton.AutoSize = true;
        radioButton.Text = title;
        radioButton.Cursor = Cursors.Hand;
        radioButton.AccessibleDescription = description;
        parent.Controls.Add(radioButton);
        radioButton.BringToFront();

        var caption = new Label
        {
            Text = description,
            Location = new Point(left + 12, 119),
            Size = new Size(140, 17),
            Font = new Font("맑은 고딕", 8F),
            ForeColor = Color.FromArgb(92, 102, 116),
            Cursor = Cursors.Hand,
        };
        caption.Click += (_, _) => { radioButton.Checked = true; radioButton.Focus(); };
        parent.Controls.Add(caption);
        caption.BringToFront();
    }

    private void UpdateDisplayModeSelection()
    {
        var docked = DisplayMode == PortalDisplayMode.TopDock;
        _topDockPreview.Selected = _topDockRadioButton.Checked;
        _floatingWindowPreview.Selected = _floatingWindowRadioButton.Checked;
        _topDockRadioButton.BackColor = _topDockPreview.BackColor;
        _floatingWindowRadioButton.BackColor = _floatingWindowPreview.BackColor;
        foreach (var preview in new[] { _topDockPreview, _floatingWindowPreview })
        {
            foreach (Control sibling in preview.Parent!.Controls)
            {
                if (sibling is Label && sibling.Left >= preview.Left && sibling.Left < preview.Right)
                    sibling.BackColor = preview.BackColor;
            }
        }
        _alwaysOnTopCheckBox.Enabled = !docked;
        _alwaysOnTopCheckBox.Text = docked
            ? "항상 위에 표시 (상단 방식에서는 항상 적용)"
            : "프로그램을 항상 위에 표시";
    }

    public string EducationOfficeCode =>
        (_educationOfficeComboBox.SelectedItem as EducationOffice ?? EducationOfficeCatalog.Default).Code;

    public int WindowOpacityPercent => _opacityTrackBar.Value;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitWithinWorkingArea(Screen.FromControl(this).WorkingArea);
    }

    private void FitWithinWorkingArea(Rectangle workingArea)
    {
        var margin = LogicalToDeviceUnits(12);
        var frameHeight = Height - ClientSize.Height;
        var maximumHeight = Math.Max(1, workingArea.Height - 2 * margin);
        // Windows can cap a top-level window when its handle is created. Size its
        // scrollable page from the laid-out controls even if the viewport is smaller.
        var contentBottom = Controls.Cast<Control>().Max(control => control.Bottom) - AutoScrollPosition.Y;
        var contentHeight = contentBottom + LogicalToDeviceUnits(6);
        AutoScrollMinSize = new Size(0, contentHeight);
        // Resize the outer height only. The vertical scrollbar changes the client
        // width; assigning that width back can introduce a horizontal scrollbar.
        Height = Math.Min(contentHeight + frameHeight, maximumHeight);
        if (contentHeight + frameHeight > maximumHeight) Top = workingArea.Top + margin;
    }

    private static string GetDisplayVersion()
    {
        return UpdateAnnouncement.CurrentVersion;
    }

    private void UpdateOpacityLabel()
    {
        _opacityValueLabel.Text = $"{_opacityTrackBar.Value}%";
    }

    private async Task UpdateActiveUsersAsync()
    {
        var summary = await UsageTelemetry.GetUsageSummaryAsync();
        if (summary is null)
        {
            _activeUsersLabel.Text = "현재 사용자 수를 확인할 수 없습니다.";
        }
        else
        {
            _activeUsersLabel.Text = $"현재 {summary.ActiveUsers:N0}명의 사용자가 원클릭 업무포털을 사용 중입니다";
        }
    }

    private static void StyleButton(Button button, string text, int width, Color backColor, Color foreColor)
    {
        button.Text = text;
        button.Width = width;
        button.Height = 30;
        button.Font = new Font("맑은 고딕", 9F);
        button.ForeColor = foreColor;
        button.BackColor = backColor;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(220, 225, 232);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(228, 238, 251);
        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(215, 229, 247);
        button.UseVisualStyleBackColor = false;
    }
}
