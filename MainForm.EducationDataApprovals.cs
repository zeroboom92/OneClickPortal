namespace BrowserThumbnailPrototype;

public sealed partial class MainForm
{
    private readonly System.Windows.Forms.Timer _educationDataTimer = new() { Interval = 5000 };
    private readonly ApprovalPollingSchedule _educationDataPolling = new();
    private EducationDataApprovalReader? _educationDataReader;
    private CancellationTokenSource? _educationDataRead;
    private Task _educationDataCleanup = Task.CompletedTask;
    private bool _waitingForEducationDataClose;
    private string _educationDataStatus = string.Empty;

    private void UpdateEducationDataApprovalMonitoring()
    {
        if (_isClosing || IsDisposed || Disposing) return;
        var office = EducationOfficeCatalog.FindByCode(_connectedEducationOfficeCode);
        if (_studentNotificationPreview || !IsBrowserConnected()
            || office is null || office.Code != AppPreferences.GetEducationOfficeCode()
            || !AppPreferences.AreEducationDataNotificationsEnabled(office.Code))
        {
            StopEducationDataApprovalMonitoring();
            return;
        }
        if (_educationDataReader is null)
        {
            _educationDataReader = new EducationDataApprovalReader();
            _educationDataStatus = "교데통 내부승인 · 첫 조회를 기다리고 있습니다.";
            _educationDataTimer.Start();
            RefreshNotificationSourceStatus();
        }
        _ = RefreshEducationDataApprovalsAsync();
    }

    private void StopEducationDataApprovalMonitoring()
    {
        _educationDataTimer.Stop();
        if (_educationDataReader is not { } reader) return;
        _educationDataReader = null;
        _educationDataRead?.Cancel();
        _educationDataPolling.Reset();
        _notificationCenter.ResetEducationDataObservations();
        _educationDataStatus = string.Empty;
        if (!_isClosing && !IsDisposed && !Disposing) RefreshNotificationSourceStatus();
        var cleanup = CloseEducationDataReaderAsync(reader);
        _educationDataCleanup = _educationDataCleanup.IsCompleted ? cleanup : Task.WhenAll(_educationDataCleanup, cleanup);
    }

    private static async Task CloseEducationDataReaderAsync(EducationDataApprovalReader reader)
    {
        try { await reader.CloseAsync(); }
        catch (Exception exception)
        {
            AppLogger.Info("EducationData", $"교데통 조회용 탭 정리를 완료하지 못했습니다 ({exception.GetType().Name}).");
        }
    }

    private async Task RefreshEducationDataApprovalsAsync(bool force = false)
    {
        if (_isClosing || IsDisposed || Disposing || _workflowRunning || !_educationDataCleanup.IsCompleted
            || _educationDataReader is not { } reader || _educationDataRead is not null
            || _devToolsPort is not int port || !IsBrowserConnected()
            || (!force && !_educationDataPolling.IsDue(Environment.TickCount64, edufineActive: false))) return;

        var office = EducationOfficeCatalog.FindByCode(_connectedEducationOfficeCode);
        if (office is null || office.Code != AppPreferences.GetEducationOfficeCode()
            || !AppPreferences.AreEducationDataNotificationsEnabled(office.Code)) return;
        var generation = _connectionGeneration;
        using var reading = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        _educationDataRead = reading;
        bool IsCurrent() => !_isClosing && !IsDisposed && !Disposing && generation == _connectionGeneration
            && ReferenceEquals(reader, _educationDataReader) && port == _devToolsPort && IsBrowserConnected()
            && office.Code == _connectedEducationOfficeCode && office.Code == AppPreferences.GetEducationOfficeCode()
            && AppPreferences.AreEducationDataNotificationsEnabled(office.Code);
        try
        {
            _educationDataPolling.RecordAttempt(Environment.TickCount64, fullScan: true);
            var result = await reader.ReadAsync(port, office, reading.Token);
            if (!IsCurrent() || reading.IsCancellationRequested) return;
            var summary = result.Requests is { } requests && result.Results is { } results
                ? $"받은 대기 요청 {requests.Count:N0}건 · 보낸 요청 {results.Count:N0}건 확인"
                : result.Status;
            _educationDataStatus = $"교데통 내부승인 · {summary} · {DateTime.Now:HH:mm:ss}";
            if (!string.IsNullOrWhiteSpace(result.Scope))
            {
                var added = _notificationCenter.ObserveEducationDataApprovals(result.Scope, result.Requests, result.Results, officeCode: office.Code);
                ShowNewNotificationPopup(added);
            }
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
            if (IsCurrent()) _educationDataStatus = "교데통 내부승인 · 조회 시간이 초과되어 다음 주기에 다시 확인합니다.";
        }
        catch (Exception exception)
        {
            if (IsCurrent()) _educationDataStatus = "교데통 내부승인 · 조회하지 못해 다음 주기에 다시 확인합니다.";
            AppLogger.Info("EducationData", $"교데통 내부승인 조회 실패 ({exception.GetType().Name}).");
        }
        finally
        {
            if (ReferenceEquals(_educationDataRead, reading)) _educationDataRead = null;
            if (IsCurrent()) RefreshNotificationSourceStatus();
        }
    }
}
