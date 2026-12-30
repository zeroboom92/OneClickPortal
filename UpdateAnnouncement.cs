using System.Reflection;

namespace BrowserThumbnailPrototype;

internal static class UpdateAnnouncement
{
    // This service notice is independent of both the installed version and prior release notes.
    public const string AnnouncementVersion = "closure-2026-12-31";
    public const string Title = "원클릭업무포털 서비스 종료 안내";
    public const string Summary = "2026년 12월 31일(목)을 마지막으로 원클릭업무포털 서비스를 종료합니다.";
    public static readonly string FullText = string.Join(Environment.NewLine + Environment.NewLine,
        Title,
        "안녕하세요. 원클릭업무포털 개발자 온영범입니다.",
        Summary,
        "최근 나이스에 올라온 정보 유출 주의 안내를 계기로 프로그램 운영에 따르는 보안 책임을 다시 생각했습니다. "
            + "개인 개발자로서 지속적인 보안 관리에 한계가 있어 고심 끝에 내린 결정입니다.",
        "2027년 1월 1일부터 프로그램 배포와 업데이트, 오류 수정 및 사용자 지원을 중단하고자 합니다.",
        "중단 이후의 사용은 개인의 선택에 맡깁니다.",
        "복무 신청을 할 때마다 같은 메뉴를 여러 번 눌러야 하는 불편을 덜고 싶어 만든 작은 프로그램이었습니다. "
            + "업무가 한결 편해졌다는 선생님들의 말씀이 개발을 이어 가는 가장 큰 힘이었습니다.",
        "그동안 보내 주신 관심과 응원에 진심으로 감사드립니다. 새해에도 늘 건강하시고 행복하시기를 기원합니다.",
        "원클릭업무포털 개발자 온영범 드림");

    public static string CurrentVersion => typeof(UpdateAnnouncement).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0]
        ?? typeof(UpdateAnnouncement).Assembly.GetName().Version?.ToString(3) ?? "1.4.10";

    public static bool ShouldShow(string? acknowledgedVersion) =>
        !string.Equals(acknowledgedVersion, AnnouncementVersion, StringComparison.Ordinal);

    // Manual replays can change the user's choice; previews never change saved preferences.
    public static bool Show(Form owner, bool force = false, bool showSettingsButton = true, bool preview = false)
    {
        if (owner.IsDisposed || owner.Disposing) return false;
        try
        {
            var alreadyHidden = !preview && !ShouldShow(AppPreferences.GetLastAcknowledgedUpdateVersion());
            if (!force && !preview && alreadyHidden) return false;
            using var dialog = new UpdateAnnouncementForm(showSettingsButton)
            {
                TopMost = owner.TopMost,
                DoNotShowAgain = alreadyHidden,
            };
            var result = dialog.ShowDialog(owner);
            if (!preview && dialog.DoNotShowAgain != alreadyHidden)
            {
                try
                {
                    AppPreferences.SetLastAcknowledgedUpdateVersion(dialog.DoNotShowAgain ? AnnouncementVersion : null);
                }
                catch (Exception exception)
                {
                    AppLogger.Error("Update", "업데이트 안내 표시 설정 저장 실패", exception);
                }
            }
            return result == DialogResult.OK && dialog.OpenSettingsRequested;
        }
        catch (Exception exception)
        {
            AppLogger.Error("Update", "업데이트 안내 표시 실패", exception);
            return false;
        }
    }
}
