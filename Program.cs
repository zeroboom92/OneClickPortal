using System;
using System.Windows.Forms;
using Velopack;

namespace BrowserThumbnailPrototype;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // This dialog-only preview never starts the portal, changes preferences or contacts a server.
        if (args.Contains("--closure-preview", StringComparer.OrdinalIgnoreCase))
        {
            ApplicationConfiguration.Initialize();
            using var notice = new UpdateAnnouncementForm(showSettingsButton: false) { ShowInTaskbar = true };
            notice.ShowDialog();
            return;
        }

        int previewIndex = Array.FindIndex(args, arg => string.Equals(arg, "--education-data-approval-preview", StringComparison.OrdinalIgnoreCase));
        if (previewIndex >= 0)
        {
            ApplicationConfiguration.Initialize();
            var code = args.ElementAtOrDefault(previewIndex + 1) ?? AppPreferences.GetEducationOfficeCode();
            var office = EducationOfficeCatalog.FindByCode(code);
            if (office is null)
            {
                MessageBox.Show("교육청 코드를 확인해 주세요.", "교데통 모의 알림", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using var simulation = new EducationDataApprovalPreviewForm(office);
            Application.Run(simulation);
            return;
        }

        // A preview skips installation integration but must not share a browser with old copies.
        var updatePreview = args.Contains("--update-preview", StringComparer.OrdinalIgnoreCase);
        var notificationPreview = args.Contains("--notification-preview", StringComparer.OrdinalIgnoreCase);
        var studentNotificationPreview = args.Contains("--student-notification-preview", StringComparer.OrdinalIgnoreCase);
        if (updatePreview || notificationPreview || studentNotificationPreview || args.Contains("--dock-preview", StringComparer.OrdinalIgnoreCase))
        {
            ApplicationConfiguration.Initialize();
            using var previewGuard = PreviewInstanceGuard.TryAcquire(out var reason);
            if (previewGuard is null)
            {
                MessageBox.Show(reason + "\r\n\r\n기존 원클릭의 트레이 아이콘을 오른쪽 클릭해 '완전히 종료'한 뒤 테스트본을 다시 실행해 주세요."
                    + "\r\n구형 테스트본은 X로 닫아도 계속 실행 중일 수 있습니다.",
                    "기존 원클릭 종료 필요", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using var preview = new MainForm(closeToTray: false, studentNotificationPreview: studentNotificationPreview)
                { Text = studentNotificationPreview ? "원클릭 업무포털 · 모의 알림 테스트" : "원클릭 업무포털 · 테스트" };
            if (updatePreview)
                preview.Shown += (_, _) => preview.ShowUpdateAnnouncement(force: true, preview: true);
            if (notificationPreview && !studentNotificationPreview)
                preview.Shown += (_, _) => preview.ShowNotificationCenter();
            Application.Run(preview);
            return;
        }
        VelopackApp.Build().Run();
        ApplicationConfiguration.Initialize();

        var requestedTask = PortalTaskRequest.Parse(args);
        if (!SingleInstanceCoordinator.TryAcquire(out var singleInstance))
        {
            if (SingleInstanceCoordinator.TrySendToRunningInstance(requestedTask))
            {
                return;
            }

            AppLogger.Info("SingleInstance", "실행 중인 창에 외부 요청을 전달하지 못해 새로 실행합니다.");
        }

        try
        {
            AppPreferences.ApplyWindowsStartupPreference();
        }
        catch (Exception exception)
        {
            AppLogger.Error("Preferences", "Windows 시작 시 자동 실행 기본값 적용 실패", exception);
        }

        try
        {
            UriSchemeRegistrar.EnsureRegistered();
        }
        catch (Exception exception)
        {
            AppLogger.Error("UriScheme", "oneclickportal:// 주소 등록 실패", exception);
        }

        using (singleInstance)
        {
            using var mainForm = new MainForm();
            singleInstance?.StartListening(mainForm.RequestPortalTask);
            mainForm.Shown += async (_, _) =>
            {
                mainForm.ShowUpdateAnnouncement();
                UsageTelemetry.Start();
                await AppUpdater.CheckForUpdatesAsync();
                if (requestedTask is not null)
                {
                    mainForm.RequestPortalTask(requestedTask);
                }
            };
            mainForm.Show();
            Application.Run(mainForm);
            UsageTelemetry.Stop();
        }
    }
}
