namespace BrowserThumbnailPrototype;

internal sealed class EducationDataApprovalPreviewForm : Form
{
    private const string Scope = "education-data-approval-simulation";
    private const string OutgoingId = "sample-outgoing-1";
    private readonly string _historyPath = Path.Combine(Path.GetTempPath(),
        $"OneClickPortal-education-data-preview-{Guid.NewGuid():N}.json");
    private readonly NotificationCenter _center;
    private EducationOffice _office;
    private readonly ComboBox _officePicker = new()
    {
        AccessibleName = "시험할 교육청",
        DisplayMember = nameof(EducationOffice.Name),
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 140,
    };
    private readonly List<string> _incomingIds = [];
    private string _outgoingStatus = "대기";
    private readonly Label _source = new() { AutoSize = true };
    private readonly Label _summary = new() { AutoSize = true, AccessibleName = "조회 결과" };
    private readonly DataGridView _entries = new();
    private readonly NotifyIcon _previewTray = new() { Icon = SystemIcons.Information, Text = "교데통 내부승인 · 모의 알림" };
    private NotificationCenterForm? _notificationWindow;
    private CancellationTokenSource? _navigation;

    public EducationDataApprovalPreviewForm(EducationOffice office)
    {
        _office = office;
        _center = new NotificationCenter(_historyPath);
        _previewTray.BalloonTipClicked += (_, _) => OpenNotificationCenter();
        _previewTray.Click += (_, _) => OpenNotificationCenter();
        UpdateWindowTitle();
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.White;
        Font = new Font("맑은 고딕", 9F);
        ClientSize = new Size(680, 390);
        MinimumSize = new Size(600, 380);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 7,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        layout.Controls.Add(new Label
        {
            AutoSize = true, Text = "모의 알림을 누르면 선택한 지역의 기존 교데통 탭에서 해당 목록이 열립니다.",
            Margin = new Padding(3, 0, 3, 6),
        }, 0, 0);
        var officeRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        officeRow.Controls.Add(new Label { AutoSize = true, Text = "시험할 교육청", Margin = new Padding(3, 7, 6, 3) });
        _officePicker.Items.AddRange(EducationOfficeCatalog.All.ToArray());
        _officePicker.SelectedItem = office;
        officeRow.Controls.Add(_officePicker);
        layout.Controls.Add(officeRow, 0, 1);
        layout.Controls.Add(_source, 0, 2);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(actions, 0, 3);
        AddButton(actions, "받은 요청 1건 추가", () =>
        {
            _incomingIds.Add($"sample-incoming-{_incomingIds.Count + 1}");
            Observe();
        });
        AddButton(actions, "보낸 요청 → 승인", () => ChangeResult("승인"));
        AddButton(actions, "보낸 요청 → 반려", () => ChangeResult("반려"));

        var repeat = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(repeat, 0, 4);
        AddButton(repeat, "같은 데이터 다시 조회", () => Observe());
        AddButton(repeat, "알림센터 열기", OpenNotificationCenter);
        AddButton(repeat, "처음부터 다시 시험", ResetSimulation);
        _summary.Margin = new Padding(3, 10, 3, 5);
        layout.Controls.Add(_summary, 0, 5);

        _entries.Dock = DockStyle.Fill;
        _entries.AccessibleName = "모의 알림 내역";
        _entries.ReadOnly = true;
        _entries.AllowUserToAddRows = false;
        _entries.AllowUserToDeleteRows = false;
        _entries.AllowUserToResizeRows = false;
        _entries.RowHeadersVisible = false;
        _entries.BackgroundColor = Color.White;
        _entries.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _entries.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _entries.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _entries.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "시간", Width = 76 });
        _entries.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "알림 내역", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
        });
        layout.Controls.Add(_entries, 0, 6);
        _officePicker.SelectedIndexChanged += (_, _) =>
        {
            if (_officePicker.SelectedItem is not EducationOffice selected || _office == selected) return;
            _office = selected;
            UpdateWindowTitle();
            ResetSimulation();
        };
        AutoScaleDimensions = new SizeF(96F, 96F);
        Observe(initial: true);
    }

    private void UpdateWindowTitle() => Text = $"{_office.Name} 교데통 내부승인 · 모의 알림 이동 시험";

    private static void AddButton(FlowLayoutPanel panel, string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, Padding = new Padding(5, 2, 5, 2) };
        button.Click += (_, _) => action();
        panel.Controls.Add(button);
    }

    private void ChangeResult(string status)
    {
        _outgoingStatus = status;
        Observe();
    }

    private void ResetSimulation()
    {
        _previewTray.Visible = false;
        _incomingIds.Clear();
        _outgoingStatus = "대기";
        _center.MarkAllRead();
        _center.ClearRead();
        _center.ResetEducationDataObservations();
        Observe(initial: true);
    }

    private void Observe(bool initial = false)
    {
        var added = _center.ObserveEducationDataApprovals(Scope, _incomingIds,
            [new EducationDataApprovalResult(OutgoingId, _outgoingStatus)], officeCode: _office.Code);
        _source.Text = $"받은 승인 요청 {_incomingIds.Count}건     내가 보낸 모의 요청 1건 · {_outgoingStatus}";
        _summary.Text = initial
            ? "첫 조회를 마쳤습니다. 지금부터 생기는 변경을 알립니다."
            : $"이번 조회에서 발생한 알림 {added.Sum(entry => entry.ItemCount)}건";
        _entries.Rows.Clear();
        foreach (var entry in _center.Entries)
            _entries.Rows.Add(entry.CreatedAt.ToLocalTime().ToString("HH:mm:ss"), $"{entry.Title}\n{entry.Message}");
        _entries.ClearSelection();
        if (added.Count > 0)
        {
            var alert = added[0];
            try
            {
                _previewTray.Visible = true;
                _previewTray.ShowBalloonTip(6000, $"[모의] {alert.Title}", alert.Message, ToolTipIcon.Info);
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _summary.Text += " · Windows 알림을 표시하지 못했습니다.";
            }
        }
    }

    private void OpenNotificationCenter()
    {
        if (IsDisposed || Disposing) return;
        if (_notificationWindow is { IsDisposed: false } existing)
        {
            existing.Activate();
            return;
        }
        var window = new NotificationCenterForm(_center, isSimulation: true, simulationFooter: "교데통 모의 알림 · 기존 교데통 탭에서 목록 열기")
        {
            StartPosition = FormStartPosition.CenterScreen,
            OpenEducationDataSourceAsync = OpenEducationDataSourceAsync,
        };
        _notificationWindow = window;
        window.FormClosed += (_, _) => _notificationWindow = null;
        window.Show(this);
    }

    private async Task<bool> OpenEducationDataSourceAsync(PortalNotification entry)
    {
        if (entry.EducationOfficeCode != _office.Code || entry.Kind is not (NotificationKind.EducationDataRequest or NotificationKind.EducationDataResult)
            || _navigation is not null || IsDisposed || Disposing) return false;
        using var navigation = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        _navigation = navigation;
        _officePicker.Enabled = false;
        var incoming = entry.Kind == NotificationKind.EducationDataRequest;
        try
        {
            await EducationDataPreviewNavigation.OpenAsync(_office, incoming, navigation.Token);
            if (IsDisposed || Disposing || navigation.IsCancellationRequested) return false;
            _summary.Text = incoming ? "실제 교데통 승인처리 목록을 열었습니다." : "실제 교데통 승인요청 목록을 열었습니다.";
            return true;
        }
        catch (OperationCanceledException) when (IsDisposed || Disposing) { return false; }
        catch (Exception exception)
        {
            var message = exception switch
            {
                InvalidOperationException => exception.Message,
                TimeoutException or OperationCanceledException => "교데통 화면을 여는 시간이 초과됐습니다. 로그인 상태를 확인하고 알림을 다시 눌러 주세요.",
                _ => $"교데통 화면을 열지 못했습니다. 원클릭의 {_office.Name} 업무포털 연결을 확인한 뒤 다시 눌러 주세요.",
            };
            if (!IsDisposed && !Disposing) _summary.Text = message;
            throw new InvalidOperationException(message, exception);
        }
        finally
        {
            _navigation = null;
            if (!IsDisposed && !Disposing) _officePicker.Enabled = true;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _navigation?.Cancel();
            _previewTray.Dispose();
            _notificationWindow?.Dispose();
            try { File.Delete(_historyPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        base.Dispose(disposing);
    }
}
