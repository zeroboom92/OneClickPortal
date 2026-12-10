using System.Drawing.Drawing2D;

namespace BrowserThumbnailPrototype;

// Native release-note illustration; it never reads or opens a user's work screens.
internal sealed class UpdateFeaturePreview : Control
{
    private static readonly Color Ink = Color.FromArgb(34, 40, 50);
    private static readonly Color Muted = Color.FromArgb(92, 102, 116);
    private static readonly Color Blue = Color.FromArgb(42, 106, 190);
    private static readonly string IconFontFamily = GetIconFontFamily();
    private readonly bool _browserChoicePreview;
    private readonly bool _approvalNotificationsPreview;
    private readonly bool _educationDataPreview;
    private readonly bool _regionalEducationDataPreview;

    public UpdateFeaturePreview() : this(UpdateHistory.Current.Version) { }

    // Keep the preceding illustration available for release-history verification.
    public UpdateFeaturePreview(string version)
    {
        _browserChoicePreview = version == "1.4.3";
        _approvalNotificationsPreview = version == "1.4.6";
        _educationDataPreview = version == "1.4.8";
        _regionalEducationDataPreview = version == "1.4.9";
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Size = new Size(532, 299);
        BackColor = Color.White;
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        if (_regionalEducationDataPreview)
        {
            AccessibleName = "전국 교데통 내부승인 알림";
            AccessibleDescription = "시험운영 중입니다. 설정에서 소속 교육청을 선택하고 ‘교데통 알림 받기’를 켭니다. "
                + "알림센터에서 새로 받은 승인 요청을 누르면 열려 있는 교데통 탭의 ‘내부승인 → 처리’로, "
                + "보낸 요청의 처리 결과를 누르면 같은 탭의 ‘내부승인 → 요청’으로 이동합니다.";
            return;
        }
        if (_educationDataPreview)
        {
            AccessibleName = "전북 교데통 내부승인 알림";
            AccessibleDescription = "설정에서 ‘교데통 알림 받기 (전북)’를 켭니다. "
                + "알림센터에서 새로 받은 승인 요청을 누르면 열려 있는 교데통 탭의 ‘내부승인 → 처리’로, "
                + "보낸 요청의 처리 결과를 누르면 같은 탭의 ‘내부승인 → 요청’으로 이동합니다.";
            return;
        }
        if (_approvalNotificationsPreview)
        {
            AccessibleName = "결재 알림을 더 편하게 확인하세요";
            AccessibleDescription = "에듀파인과 나이스의 읽지 않은 결재 알림을 확인합니다. "
                + "같은 종류는 한 줄로 모아 표시하고 모두 확인을 누르면 목록에서 사라집니다. "
                + "설정의 나이스 결재 선택 메뉴 사용은 기본으로 꺼져 있습니다. "
                + "필요한 경우에만 켜면 결재 버튼에서 에듀파인 또는 나이스를 선택할 수 있습니다. "
                + "기본은 기존 에듀파인 바로가기입니다.";
            return;
        }
        if (_browserChoicePreview)
        {
            AccessibleName = "크롬 또는 엣지로 로그인하고 연결하기";
            AccessibleDescription = "설정의 로그인 브라우저에서 Chrome 또는 Edge를 선택합니다. "
                + "원클릭의 로그인 버튼으로 선택한 브라우저를 열고 로그인한 뒤 연결을 누릅니다. "
                + "로그인·인증서 선택과 최종 상신·결재는 사용자가 직접 진행합니다.";
            return;
        }
        AccessibleName = "교외체험학습 보고서 미상신 알림";
        AccessibleDescription = "아침에 연결하면 교외체험학습 미상신 보고서를 먼저 확인합니다. "
            + "미확인 알림이 있으면 설정 옆 종 버튼에 빨간 점이 표시됩니다. "
            + "종을 눌러 알림 목록을 열고 보고서 알림을 누르면 보고서관리로 이동해 조회합니다. "
            + "이후 10분마다 확인하며, 같은 보고서는 중복으로 알리지 않습니다.";
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 2 || Height < 2) return;
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(BackColor);
        var scale = Math.Min(Width / 532f, Height / 299f);
        if (_educationDataPreview || _regionalEducationDataPreview)
        {
            DrawEducationDataNotifications(graphics, scale, _regionalEducationDataPreview);
            return;
        }
        if (_approvalNotificationsPreview)
        {
            DrawApprovalNotifications(graphics, scale);
            return;
        }
        if (_browserChoicePreview)
        {
            DrawBrowserChoice(graphics, scale);
            return;
        }
        Rectangle R(float x, float y, float width, float height) => new(
            (int)Math.Round(x * scale), (int)Math.Round(y * scale),
            (int)Math.Round(width * scale), (int)Math.Round(height * scale));

        using (var background = new SolidBrush(Color.FromArgb(247, 249, 252)))
        using (var border = new Pen(Color.FromArgb(226, 232, 240), scale))
        using (var card = RoundedRectangle(new RectangleF(scale / 2, scale / 2,
            531 * scale, 298 * scale), 10 * scale))
        {
            graphics.FillPath(background, card);
            graphics.DrawPath(border, card);
        }
        DrawText(graphics, "아침 연결 직후 먼저 확인", R(24, 18, 484, 28),
            16 * scale, Ink, bold: true);
        DrawText(graphics, "설정 옆 종 버튼", R(24, 68, 192, 22),
            12 * scale, Muted);

        // A compact toolbar keeps the bell's location and unread dot easy to recognize.
        DrawSurface(graphics, R(24, 96, 192, 56), Color.White, Color.FromArgb(221, 228, 237), 7 * scale);
        DrawText(graphics, "업무포털", R(36, 110, 96, 28), 13 * scale, Ink, bold: true);
        DrawSurface(graphics, R(144, 112, 26, 24), Color.FromArgb(229, 239, 255), Color.FromArgb(202, 220, 245), 4 * scale);
        DrawSurface(graphics, R(178, 112, 26, 24), Color.FromArgb(241, 244, 248), Color.FromArgb(220, 225, 232), 4 * scale);
        DrawSystemIcon(graphics, "\uEA8F", R(144, 112, 26, 24), scale);
        DrawSystemIcon(graphics, "\uE713", R(178, 112, 26, 24), scale);
        using (var unread = new SolidBrush(Color.FromArgb(218, 64, 77)))
            graphics.FillEllipse(unread, R(162, 113, 5, 5));
        DrawText(graphics, "빨간 점이 뜨면 알림 확인", R(24, 158, 192, 20),
            11 * scale, Muted);

        using (var arrow = new Pen(Blue, 2 * scale))
        {
            arrow.StartCap = LineCap.Round;
            arrow.EndCap = LineCap.Round;
            graphics.DrawLine(arrow, 226 * scale, 124 * scale, 244 * scale, 124 * scale);
            graphics.DrawLine(arrow, 239 * scale, 119 * scale, 244 * scale, 124 * scale);
            graphics.DrawLine(arrow, 239 * scale, 129 * scale, 244 * scale, 124 * scale);
            graphics.DrawLine(arrow, 382 * scale, 188 * scale, 382 * scale, 198 * scale);
            graphics.DrawLine(arrow, 377 * scale, 193 * scale, 382 * scale, 198 * scale);
            graphics.DrawLine(arrow, 387 * scale, 193 * scale, 382 * scale, 198 * scale);
        }

        DrawSurface(graphics, R(256, 64, 252, 118), Color.White, Color.FromArgb(221, 228, 237), 8 * scale);
        DrawText(graphics, "알림", R(272, 73, 104, 24), 14 * scale, Ink, bold: true);
        DrawText(graphics, "모두 확인", R(390, 74, 102, 22), 11 * scale, Blue,
            alignment: TextFormatFlags.Right);

        DrawSurface(graphics, R(268, 103, 228, 67), Color.FromArgb(237, 245, 255), Color.FromArgb(218, 232, 250), 5 * scale);
        using (var unread = new SolidBrush(Blue))
            graphics.FillEllipse(unread, R(280, 120, 5, 5));
        DrawText(graphics, "교외체험학습 보고서", R(292, 109, 192, 24), 13 * scale, Ink, bold: true);
        DrawText(graphics, "미상신 1건", R(292, 138, 192, 22), 12 * scale, Blue, bold: true);

        DrawSurface(graphics, R(24, 207, 484, 40), Color.FromArgb(237, 245, 255),
            Color.FromArgb(202, 220, 245), 6 * scale);
        DrawText(graphics, "알림을 누르면 보고서관리로 이동 · 조회", R(36, 213, 460, 28),
            14 * scale, Blue, bold: true,
            alignment: TextFormatFlags.HorizontalCenter);
        DrawText(graphics, "이후 10분마다 확인 · 같은 보고서는 중복 알림 없음",
            R(24, 265, 484, 18), 11 * scale, Muted,
            alignment: TextFormatFlags.HorizontalCenter);
    }

    private static void DrawEducationDataNotifications(Graphics graphics, float scale, bool regional)
    {
        Rectangle R(int x, int y, int width, int height) => new(
            (int)Math.Round(x * scale), (int)Math.Round(y * scale),
            (int)Math.Round(width * scale), (int)Math.Round(height * scale));
        var border = Color.FromArgb(216, 226, 238);
        var lightBlue = Color.FromArgb(235, 244, 255);
        DrawSurface(graphics, R(1, 1, 530, 297), Color.FromArgb(247, 249, 252), border, 10 * scale);
        if (regional)
        {
            DrawText(graphics, "설정", R(26, 13, 56, 25), 15 * scale, Ink, bold: true);
            DrawSurface(graphics, R(438, 13, 76, 25), Color.FromArgb(255, 245, 221),
                Color.FromArgb(242, 222, 177), 5 * scale);
            DrawText(graphics, "시험운영", R(438, 13, 76, 25), 12 * scale, Color.FromArgb(129, 83, 22),
                bold: true, alignment: TextFormatFlags.HorizontalCenter);
            DrawSurface(graphics, R(18, 44, 496, 44), Color.White, border, 7 * scale);
            DrawText(graphics, "소속 교육청", R(31, 48, 96, 35), 14 * scale, Ink);
            DrawSurface(graphics, R(131, 50, 132, 31), Color.White, border, 5 * scale);
            DrawText(graphics, "지역 선택", R(143, 50, 89, 31), 13 * scale, Muted);
            using (var caret = new Pen(Muted, 1.5f * scale))
                graphics.DrawLines(caret, new[]
                {
                    new PointF(239 * scale, 64 * scale), new PointF(244 * scale, 69 * scale),
                    new PointF(249 * scale, 64 * scale),
                });
            DrawSettingCheck(291, 56);
            DrawText(graphics, "교데통 알림 받기", R(319, 48, 179, 35), 15 * scale, Ink);
        }
        else
        {
            DrawSurface(graphics, R(18, 18, 496, 59), Color.White, border, 7 * scale);
            DrawText(graphics, "설정", R(34, 29, 56, 36), 16 * scale, Ink, bold: true);
            DrawSettingCheck(100, 37);
            DrawText(graphics, "교데통 알림 받기 (전북)", R(128, 29, 366, 36), 16 * scale, Ink);
        }

        void DrawSettingCheck(int x, int y)
        {
            DrawSurface(graphics, R(x, y, 19, 19), Blue, Blue, 3 * scale);
            using var check = new Pen(Color.White, 2 * scale);
            graphics.DrawLines(check, new[]
            {
                new PointF((x + 4) * scale, (y + 9) * scale), new PointF((x + 8) * scale, (y + 13) * scale),
                new PointF((x + 15) * scale, (y + 5) * scale),
            });
        }

        DrawText(graphics, "알림센터", R(25, 94, 211, 32), 16 * scale, Ink, bold: true);
        DrawText(graphics, "열려 있는 교데통 탭", R(302, 94, 203, 32), 16 * scale, Ink, bold: true);

        void DrawRoute(int y, string notification, string menu)
        {
            DrawSurface(graphics, R(18, y, 225, 57), lightBlue, border, 6 * scale);
            DrawText(graphics, notification, R(31, y + 10, 198, 37), 15 * scale, Ink, bold: true);
            DrawText(graphics, "→", R(248, y + 9, 39, 38), 19 * scale, Muted,
                alignment: TextFormatFlags.HorizontalCenter);
            DrawSurface(graphics, R(292, y, 222, 57), Color.White, border, 6 * scale);
            DrawText(graphics, "내부승인", R(304, y + 10, 84, 37), 15 * scale, Ink);
            DrawText(graphics, "›", R(386, y + 10, 25, 37), 17 * scale, Muted,
                alignment: TextFormatFlags.HorizontalCenter);
            DrawText(graphics, menu, R(421, y + 10, 76, 37), 16 * scale, Blue, bold: true);
        }
        DrawRoute(134, "새로 받은 승인 요청", "처리");
        DrawRoute(207, "보낸 요청의 처리 결과", "요청");
    }

    private static void DrawApprovalNotifications(Graphics graphics, float scale)
    {
        Rectangle R(float x, float y, float width, float height) => new(
            (int)Math.Round(x * scale), (int)Math.Round(y * scale),
            (int)Math.Round(width * scale), (int)Math.Round(height * scale));
        using (var background = new SolidBrush(Color.FromArgb(247, 249, 252)))
        using (var border = new Pen(Color.FromArgb(226, 232, 240), scale))
        using (var card = RoundedRectangle(new RectangleF(scale / 2, scale / 2,
            531 * scale, 298 * scale), 10 * scale))
        {
            graphics.FillPath(background, card);
            graphics.DrawPath(border, card);
        }
        DrawText(graphics, "에듀파인·나이스 알림을 한눈에", R(20, 16, 492, 29),
            16 * scale, Ink, bold: true);

        var borderColor = Color.FromArgb(221, 228, 237);
        var alertFill = Color.FromArgb(237, 245, 255);
        DrawSurface(graphics, R(20, 62, 244, 190), Color.White, borderColor, 8 * scale);
        DrawText(graphics, "읽지 않은 알림", R(32, 73, 140, 24), 13 * scale, Ink, bold: true);
        DrawText(graphics, "모두 확인", R(177, 74, 75, 22), 11 * scale, Blue,
            alignment: TextFormatFlags.Right);
        DrawSurface(graphics, R(30, 108, 224, 46), alertFill, Color.FromArgb(218, 232, 250), 5 * scale);
        DrawSurface(graphics, R(30, 162, 224, 46), alertFill, Color.FromArgb(218, 232, 250), 5 * scale);
        using (var dot = new SolidBrush(Blue))
        {
            graphics.FillEllipse(dot, R(42, 128, 5, 5));
            graphics.FillEllipse(dot, R(42, 182, 5, 5));
        }
        DrawText(graphics, "에듀파인 결재대기 2건", R(57, 116, 188, 29), 12 * scale, Ink, bold: true);
        DrawText(graphics, "나이스 결재대기 1건", R(57, 170, 188, 29), 12 * scale, Ink, bold: true);
        DrawText(graphics, "같은 종류는 한 줄로 모아 표시", R(30, 222, 224, 19),
            10.5f * scale, Muted, alignment: TextFormatFlags.HorizontalCenter);

        DrawSurface(graphics, R(280, 62, 232, 190), Color.White, borderColor, 8 * scale);
        DrawText(graphics, "필요한 분만 설정에서 켜세요", R(292, 73, 208, 24),
            12 * scale, Ink, bold: true);
        // The unchecked box depicts the default. The menu below is an example
        // of the optional enabled setting, rather than a live interactive control.
        DrawSurface(graphics, R(293, 111, 12, 12), Color.White, Color.FromArgb(139, 149, 163), 2 * scale);
        DrawText(graphics, "나이스 결재 선택 메뉴 사용", R(312, 105, 188, 24),
            11 * scale, Ink);
        DrawText(graphics, "기본 설정: 꺼짐", R(312, 129, 188, 18), 10 * scale, Muted);

        DrawSurface(graphics, R(292, 155, 48, 26), Color.FromArgb(220, 206, 247),
            Color.FromArgb(206, 187, 239), 5 * scale);
        DrawText(graphics, "결재", R(296, 157, 40, 22), 12 * scale, Ink, bold: true,
            alignment: TextFormatFlags.HorizontalCenter);
        DrawText(graphics, "켰을 때 선택 메뉴", R(350, 158, 150, 20), 10 * scale, Muted);

        DrawSurface(graphics, R(292, 187, 208, 54), Color.White, borderColor, 4 * scale);
        DrawText(graphics, "에듀파인 결재대기", R(303, 189, 186, 24), 11 * scale, Ink);
        DrawText(graphics, "나이스 결재대기", R(303, 215, 186, 24), 11 * scale, Ink);
        using (var separator = new Pen(Color.FromArgb(238, 241, 245), scale))
            graphics.DrawLine(separator, 300 * scale, 214 * scale, 492 * scale, 214 * scale);

        DrawText(graphics, "기본은 기존 에듀파인 바로가기", R(20, 265, 492, 22),
            12 * scale, Blue, bold: true, alignment: TextFormatFlags.HorizontalCenter);
    }

    private static void DrawBrowserChoice(Graphics graphics, float scale)
    {
        Rectangle R(float x, float y, float width, float height) => new(
            (int)Math.Round(x * scale), (int)Math.Round(y * scale),
            (int)Math.Round(width * scale), (int)Math.Round(height * scale));
        using (var background = new SolidBrush(Color.FromArgb(247, 249, 252)))
        using (var border = new Pen(Color.FromArgb(226, 232, 240), scale))
        using (var card = RoundedRectangle(new RectangleF(scale / 2, scale / 2,
            531 * scale, 298 * scale), 10 * scale))
        {
            graphics.FillPath(background, card);
            graphics.DrawPath(border, card);
        }
        DrawText(graphics, "원하는 브라우저로 시작하세요", R(24, 18, 484, 28),
            16 * scale, Ink, bold: true);

        var borderColor = Color.FromArgb(221, 228, 237);
        DrawSurface(graphics, R(24, 68, 192, 146), Color.White, borderColor, 8 * scale);
        DrawText(graphics, "1  브라우저 선택", R(36, 78, 168, 24), 14 * scale, Ink, bold: true);
        DrawText(graphics, "설정 > 로그인 브라우저", R(36, 111, 168, 20), 11 * scale, Muted);
        DrawSurface(graphics, R(36, 146, 80, 36), Color.FromArgb(237, 245, 255),
            Color.FromArgb(120, 163, 221), 6 * scale);
        DrawText(graphics, "Chrome", R(40, 150, 72, 28), 13 * scale, Blue, bold: true,
            alignment: TextFormatFlags.HorizontalCenter);
        DrawSurface(graphics, R(124, 146, 80, 36), Color.FromArgb(247, 249, 252),
            borderColor, 6 * scale);
        DrawText(graphics, "Edge", R(128, 150, 72, 28), 13 * scale, Ink,
            alignment: TextFormatFlags.HorizontalCenter);

        DrawSurface(graphics, R(244, 68, 120, 146), Color.White, borderColor, 8 * scale);
        DrawText(graphics, "2  로그인", R(254, 78, 100, 24), 14 * scale, Ink, bold: true);
        DrawText(graphics, "선택한 브라우저", R(250, 111, 108, 20), 11 * scale, Muted,
            alignment: TextFormatFlags.HorizontalCenter);
        DrawSurface(graphics, R(260, 145, 88, 34), Color.FromArgb(49, 124, 213),
            Color.FromArgb(49, 124, 213), 5 * scale);
        DrawText(graphics, "로그인", R(264, 148, 80, 28), 13 * scale, Color.White, bold: true,
            alignment: TextFormatFlags.HorizontalCenter);
        DrawText(graphics, "로그인은 직접 진행", R(248, 185, 112, 18), 10 * scale, Muted,
            alignment: TextFormatFlags.HorizontalCenter);

        DrawSurface(graphics, R(392, 68, 116, 146), Color.White, borderColor, 8 * scale);
        DrawText(graphics, "3  연결", R(404, 78, 92, 24), 14 * scale, Ink, bold: true);
        DrawText(graphics, "로그인을 마친 뒤", R(398, 111, 104, 20), 11 * scale, Muted,
            alignment: TextFormatFlags.HorizontalCenter);
        DrawSurface(graphics, R(406, 145, 88, 34), Color.FromArgb(45, 162, 126),
            Color.FromArgb(45, 162, 126), 5 * scale);
        DrawText(graphics, "연결", R(410, 148, 80, 28), 13 * scale, Color.White, bold: true,
            alignment: TextFormatFlags.HorizontalCenter);
        DrawText(graphics, "업무 버튼 사용", R(400, 185, 100, 18), 10 * scale, Muted,
            alignment: TextFormatFlags.HorizontalCenter);

        using (var arrow = new Pen(Blue, 2 * scale))
        {
            arrow.StartCap = LineCap.Round;
            arrow.EndCap = LineCap.Round;
            foreach (var x in new[] { 222, 370 })
            {
                graphics.DrawLine(arrow, x * scale, 141 * scale, (x + 15) * scale, 141 * scale);
                graphics.DrawLine(arrow, (x + 10) * scale, 136 * scale, (x + 15) * scale, 141 * scale);
                graphics.DrawLine(arrow, (x + 10) * scale, 146 * scale, (x + 15) * scale, 141 * scale);
            }
        }
        DrawSurface(graphics, R(24, 234, 484, 42), Color.FromArgb(237, 245, 255),
            Color.FromArgb(202, 220, 245), 6 * scale);
        DrawText(graphics, "로그인 · 인증서 선택 · 최종 상신은 직접 진행합니다.", R(34, 241, 464, 28),
            12 * scale, Blue, alignment: TextFormatFlags.HorizontalCenter);
    }

    private static void DrawSystemIcon(Graphics graphics, string glyph, Rectangle bounds, float scale)
    {
        using var font = new Font(IconFontFamily, 16 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        TextRenderer.DrawText(graphics, glyph, font, bounds, Color.FromArgb(74, 84, 100),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    private static void DrawSurface(Graphics graphics, Rectangle bounds, Color background, Color borderColor, float radius)
    {
        using var path = RoundedRectangle(bounds, radius);
        using var fill = new SolidBrush(background);
        using var border = new Pen(borderColor);
        graphics.FillPath(fill, path);
        graphics.DrawPath(border, path);
    }

    private static void DrawText(Graphics graphics, string text, Rectangle bounds, float pixels, Color color,
        bool bold = false, TextFormatFlags alignment = TextFormatFlags.Left)
    {
        using var font = new Font("맑은 고딕", pixels, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        TextRenderer.DrawText(graphics, text, font, bounds, color,
            alignment | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    private static string GetIconFontFamily()
    {
        using var font = new Font("Segoe Fluent Icons", 12F);
        return font.Name == "Segoe Fluent Icons" ? font.Name : "Segoe MDL2 Assets";
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
