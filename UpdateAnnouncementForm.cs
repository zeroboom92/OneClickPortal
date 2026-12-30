using System.Drawing.Drawing2D;

namespace BrowserThumbnailPrototype;

internal sealed class UpdateAnnouncementForm : Form
{
    private readonly CheckBox _doNotShowAgainCheckBox = new();
    private readonly FlowLayoutPanel _actions = new();
    private readonly NoticePicture _letter = new();
    private readonly RichTextBox _largeText = new();
    private readonly Button _textButton = CreateButton("큰 글씨");
    private readonly Stream? _imageStream;
    private readonly Font _readingFont = new("궁서체", 16F);

    public bool OpenSettingsRequested { get; private set; }
    public bool DoNotShowAgain
    {
        get => _doNotShowAgainCheckBox.Checked;
        set => _doNotShowAgainCheckBox.Checked = value;
    }

    public UpdateAnnouncementForm(bool showSettingsButton = true)
    {
        Text = UpdateAnnouncement.Title;
        AccessibleDescription = UpdateAnnouncement.Summary;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(600, 956);
        Font = new Font("맑은 고딕", 9F);
        BackColor = Color.White;
        ForeColor = Color.FromArgb(34, 40, 50);

        _letter.Dock = DockStyle.Fill;
        _letter.SizeMode = PictureBoxSizeMode.Zoom;
        _letter.BackColor = Color.FromArgb(245, 242, 237);
        _letter.AccessibleName = UpdateAnnouncement.Title;
        _letter.AccessibleDescription = UpdateAnnouncement.FullText;
        _imageStream = typeof(UpdateAnnouncementForm).Assembly.GetManifestResourceStream("OneClickPortal.ServiceClosure.png");
        if (_imageStream is not null)
        {
            try
            {
                _letter.Image = Image.FromStream(_imageStream);
            }
            catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException)
            {
                AppLogger.Error("Update", "서비스 종료 공지 그림을 열 수 없어 글로 표시합니다.", ex);
            }
        }

        _largeText.Dock = DockStyle.Fill;
        _largeText.ReadOnly = true;
        _largeText.BorderStyle = BorderStyle.None;
        _largeText.BackColor = Color.FromArgb(255, 248, 237);
        _largeText.ForeColor = ForeColor;
        _largeText.Font = _readingFont;
        _largeText.DetectUrls = false;
        _largeText.ScrollBars = RichTextBoxScrollBars.Vertical;
        _largeText.AccessibleName = "서비스 종료 공지 전문";
        _largeText.Text = UpdateAnnouncement.FullText;
        _largeText.SelectAll();
        _largeText.SelectionIndent = _largeText.SelectionRightIndent = 18;
        _largeText.Select(0, UpdateAnnouncement.Title.Length);
        using var heading = new Font(_readingFont, FontStyle.Bold);
        _largeText.SelectionFont = heading;
        _largeText.SelectionColor = Color.FromArgb(31, 60, 82);
        int summaryStart = _largeText.Text.IndexOf(UpdateAnnouncement.Summary, StringComparison.Ordinal);
        if (summaryStart >= 0)
        {
            _largeText.Select(summaryStart, UpdateAnnouncement.Summary.Length);
            _largeText.SelectionColor = Color.FromArgb(166, 49, 18);
        }
        _largeText.Select(0, 0);

        _actions.Dock = DockStyle.Bottom;
        _actions.AutoSize = true;
        _actions.Padding = new Padding(10, 7, 10, 7);
        _actions.FlowDirection = FlowDirection.RightToLeft;
        _actions.TabIndex = 0;

        var confirm = CreateButton("확인", primary: true);
        confirm.DialogResult = DialogResult.OK;
        AcceptButton = confirm;
        _actions.Controls.Add(confirm);

        if (showSettingsButton)
        {
            var settings = CreateButton("설정 열기");
            settings.Click += (_, _) =>
            {
                OpenSettingsRequested = true;
                DialogResult = DialogResult.OK;
            };
            _actions.Controls.Add(settings);
        }

        var history = CreateButton("이전 업데이트 보기");
        history.Click += (_, _) =>
        {
            using var dialog = new UpdateHistoryForm { TopMost = TopMost };
            dialog.ShowDialog(this);
        };
        _actions.Controls.Add(history);

        _textButton.Enabled = _letter.Image is not null;
        _textButton.Click += (_, _) => ShowText(!_largeText.Visible);
        _actions.Controls.Add(_textButton);
        _doNotShowAgainCheckBox.Text = "이 공지 다시 보지 않기";
        _doNotShowAgainCheckBox.AutoSize = true;
        _doNotShowAgainCheckBox.Margin = new Padding(6, 10, 8, 6);
        _actions.Controls.Add(_doNotShowAgainCheckBox);

        Controls.Add(_letter);
        Controls.Add(_largeText);
        Controls.Add(_actions);
        ShowText(_letter.Image is null);
    }

    private void ShowText(bool enabled)
    {
        _letter.Visible = !enabled;
        _largeText.Visible = enabled;
        _textButton.Text = enabled ? "그림 보기" : "큰 글씨";
        if (enabled && Visible)
        {
            _largeText.Select(0, 0);
            _largeText.ScrollToCaret();
            _largeText.Focus();
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Keep the entire 2:3 letter and the buttons visible, including above the taskbar.
        var area = Screen.FromControl(this).WorkingArea;
        int pageHeight = Math.Min(LogicalToDeviceUnits(960),
            area.Height - (Height - ClientSize.Height) - LogicalToDeviceUnits(24) - _actions.Height);
        int width = Math.Min(area.Width - (Width - ClientSize.Width),
            Math.Max(LogicalToDeviceUnits(600), pageHeight * 2 / 3));
        ClientSize = new Size(width, pageHeight + _actions.Height);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
    }

    private static Button CreateButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(72, 32),
            Padding = new Padding(6, 0, 6, 0),
            BackColor = primary ? Color.FromArgb(49, 91, 127) : Color.FromArgb(241, 244, 248),
            ForeColor = primary ? Color.White : Color.FromArgb(60, 75, 94),
        };
        button.FlatAppearance.BorderColor = primary ? button.BackColor : Color.FromArgb(220, 225, 232);
        return button;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _letter.Image?.Dispose();
            _imageStream?.Dispose();
            _readingFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class NoticePicture : PictureBox
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            base.OnPaint(e);
        }
    }
}
