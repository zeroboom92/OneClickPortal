using System.Text.Json;

namespace BrowserThumbnailPrototype;

internal enum PortalTaskKind
{
    NiceHome,
    Leave,
    BusinessTrip,
    EdufineHome,
    Draft,
    PurchaseRequest,
    Approval,
    Budget,
    FieldTripReportManagement,
    FieldTripApplicationManagement,
    AbsenceReportManagement,
    NiceApproval,
    EducationDataIncoming,
    EducationDataOutgoing,
}

internal sealed record WorkflowResult(
    string Message,
    IntPtr ForegroundWindow = default,
    bool KeepActivatedBrowser = false);

internal sealed class PortalSessionExpiredException : InvalidOperationException
{
    public PortalSessionExpiredException(string systemName, string message)
        : base(message)
    {
        SystemName = systemName;
    }

    public string SystemName { get; }
}

internal enum SessionSystemState
{
    Healthy,
    Pending,
    Failed,
    Expired,
    Missing,
}

internal sealed record SessionSystemResult(
    string SystemName,
    SessionSystemState State,
    string Message,
    bool RequiresAttention = false);

internal sealed partial class PortalWorkflowController
{
    private readonly int _devToolsPort;
    private readonly EducationOffice _educationOffice;
    private readonly Action<string> _reportProgress;
    private readonly Action? _prepareBrowserWindowForBackground;

    public PortalWorkflowController(
        int devToolsPort,
        EducationOffice educationOffice,
        Action<string> reportProgress,
        Action? prepareBrowserWindowForBackground = null)
    {
        _devToolsPort = devToolsPort;
        _educationOffice = educationOffice;
        _reportProgress = reportProgress;
        _prepareBrowserWindowForBackground = prepareBrowserWindowForBackground;
    }

    public async Task<WorkflowResult> RunAsync(PortalTaskKind taskKind, CancellationToken cancellationToken = default)
    {
        AppLogger.Info("Workflow", $"{taskKind} 시작");
        try
        {
            var result = await (taskKind switch
            {
                PortalTaskKind.NiceHome => OpenSystemHomeAsync(
                    "나이스",
                    _educationOffice.NiceDomain,
                    "나이스",
                    WaitForNiceReadyAsync,
                    cancellationToken),
                PortalTaskKind.Leave => OpenNiceApplicationAsync(
                    "복무",
                    "개인근무상황관리",
                    "근무상황신청",
                    cancellationToken),
                PortalTaskKind.BusinessTrip => OpenNiceApplicationAsync(
                    "출장",
                    "개인출장관리",
                    "출장신청",
                    cancellationToken),
                PortalTaskKind.EdufineHome => OpenSystemHomeAsync(
                    "K-에듀파인",
                    _educationOffice.EdufineDomain,
                    "K-에듀파인",
                    WaitForEdufineReadyAsync,
                    cancellationToken),
                PortalTaskKind.Draft => OpenDraftAsync(cancellationToken),
                PortalTaskKind.PurchaseRequest => OpenPurchaseRequestAsync(cancellationToken),
                PortalTaskKind.Approval => OpenEdufineOverviewAsync(approval: true, cancellationToken),
                PortalTaskKind.NiceApproval => OpenNiceApprovalAsync(cancellationToken),
                PortalTaskKind.EducationDataIncoming => OpenEducationDataApprovalAsync(incoming: true, cancellationToken),
                PortalTaskKind.EducationDataOutgoing => OpenEducationDataApprovalAsync(incoming: false, cancellationToken),
                PortalTaskKind.Budget => OpenEdufineOverviewAsync(approval: false, cancellationToken),
                PortalTaskKind.FieldTripReportManagement => OpenFieldTripReportManagementAsync(cancellationToken),
                PortalTaskKind.FieldTripApplicationManagement or PortalTaskKind.AbsenceReportManagement =>
                    OpenStudentManagementAsync(taskKind, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(taskKind)),
            });
            AppLogger.Info("Workflow", $"{taskKind} 완료");
            return result;
        }
        catch (Exception exception)
        {
            AppLogger.Error("Workflow", $"{taskKind} 실패", exception);
            throw;
        }
    }

    public async Task PrepareApplicationTargetsAsync(CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? afterNiceReady = null)
    {
        AppLogger.Info("Connection", "업무 시스템 준비 시작");
        await TryCloseVisiblePortalNoticeAsync(cancellationToken);

        _reportProgress("나이스를 미리 여는 중");
        var niceTarget = await EnsureApplicationTargetAsync(
            _educationOffice.NiceDomain,
            "나이스",
            "나이스",
            _educationOffice.NiceUri,
            cancellationToken);
        await using (var niceSession = await DevToolsSession.ConnectAsync(
            _devToolsPort,
            niceTarget.Id,
            cancellationToken))
        {
            await WaitForNiceReadyAsync(niceSession, cancellationToken);
            await TryCloseVisibleNiceNoticeDialogAsync(niceSession, cancellationToken);
        }
        AppLogger.Info("Connection", "나이스 준비 완료");

        // The first report check belongs before Edufine preparation and all automatic
        // monitors. Existing callers can omit the optional connection-priority hook.
        if (afterNiceReady is not null) await afterNiceReady(cancellationToken);

        _reportProgress("K-에듀파인을 미리 여는 중");
        var edufineTarget = await EnsureApplicationTargetAsync(
            _educationOffice.EdufineDomain,
            "에듀파인",
            "K-에듀파인",
            _educationOffice.EdufineUri,
            cancellationToken);
        await using (var edufineSession = await DevToolsSession.ConnectAsync(
            _devToolsPort,
            edufineTarget.Id,
            cancellationToken))
        {
            await WaitForEdufineReadyAsync(edufineSession, cancellationToken);
            await TryCloseVisibleEdufineNoticeAsync(edufineSession, cancellationToken);
        }
        AppLogger.Info("Connection", "K-에듀파인 준비 완료");

        _reportProgress("나이스와 K-에듀파인 준비 완료");
        AppLogger.Info("Connection", "업무 시스템 준비 완료");
    }

    public async Task<IReadOnlyList<SessionSystemResult>> ExtendExpiringSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        AppLogger.Info("SessionRefresh", "업무포털·나이스·K-에듀파인 세션 상태 확인 시작");
        var targets = await DevToolsDiscovery.GetTargetsAsync(_devToolsPort, cancellationToken);
        var checks = new[]
        {
            RunSessionCheckWithTimeoutAsync(
                "업무포털",
                token => CheckPortalSessionAsync(targets, token),
                cancellationToken),
            RunSessionCheckWithTimeoutAsync(
                "나이스",
                token => ExtendApplicationSessionAsync(targets, "나이스", _educationOffice.NiceDomain, token),
                cancellationToken),
            RunSessionCheckWithTimeoutAsync(
                "K-에듀파인",
                token => ExtendApplicationSessionAsync(targets, "K-에듀파인", _educationOffice.EdufineDomain, token),
                cancellationToken),
        };
        return await Task.WhenAll(checks);
    }

    private static async Task<SessionSystemResult> RunSessionCheckWithTimeoutAsync(
        string systemName,
        Func<CancellationToken, Task<SessionSystemResult>> check,
        CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            return await check(timeoutSource.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            AppLogger.Info("SessionRefresh", $"{systemName}: 상태 확인이 15초를 넘었습니다.");
            return new SessionSystemResult(systemName, SessionSystemState.Failed, $"{systemName} 상태 확인 시간 초과");
        }
    }

    private async Task<SessionSystemResult> CheckPortalSessionAsync(
        IReadOnlyCollection<DevToolsTarget> targets,
        CancellationToken cancellationToken)
    {
        const string systemName = "업무포털";
        var target = FindPageTarget(targets, _educationOffice.PortalDomain);
        if (target is null)
        {
            AppLogger.Info("SessionRefresh", "업무포털: 열린 화면이 없어 확인을 건너뜁니다.");
            return new SessionSystemResult(systemName, SessionSystemState.Missing, "업무포털 화면이 열려 있지 않습니다.");
        }

        try
        {
            await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, cancellationToken);
            await session.ResumeBackgroundPageAsync(cancellationToken);
            var state = await session.EvaluateStringAsync(PortalSessionStateScript(), cancellationToken);
            if (string.Equals(state, "LOGGED_OUT", StringComparison.Ordinal))
            {
                AppLogger.Info("SessionRefresh", "업무포털: 로그아웃 안내 화면을 확인했습니다.");
                return new SessionSystemResult(
                    systemName,
                    SessionSystemState.Expired,
                    "업무포털이 로그아웃되었습니다. 브라우저에서 다시 로그인해 주세요.");
            }

            if (string.Equals(state, "HTTP_OK_OFFICIAL_CLICK", StringComparison.Ordinal)
                || string.Equals(state, "HTTP_OK_RECENT", StringComparison.Ordinal))
            {
                AppLogger.Info(
                    "SessionRefresh",
                    "업무포털: 공식 세션 시간 초기화 버튼의 요청이 HTTP 성공으로 완료되었습니다.");
                return new SessionSystemResult(
                    systemName,
                    SessionSystemState.Healthy,
                    "업무포털 공식 연장 요청 HTTP 성공");
            }

            if (string.Equals(state, "STARTED", StringComparison.Ordinal)
                || string.Equals(state, "IN_FLIGHT", StringComparison.Ordinal)
                || string.Equals(state, "LOADING", StringComparison.Ordinal))
            {
                AppLogger.Info("SessionRefresh", $"업무포털: 공식 세션 확인 진행 중. 상태={state}");
                return new SessionSystemResult(systemName, SessionSystemState.Pending, $"업무포털 확인 {state}");
            }

            if (string.Equals(state, "RECOVERY_REQUIRED", StringComparison.Ordinal))
            {
                AppLogger.Info(
                    "SessionRefresh",
                    "업무포털: 공식 연장 요청이 15초 넘게 끝나지 않아 종료 여부를 확인할 수 없습니다. 새 클릭은 보내지 않습니다.");
                return new SessionSystemResult(
                    systemName,
                    SessionSystemState.Failed,
                    "업무포털 연장 요청의 종료를 확인할 수 없습니다. 업무포털 화면을 확인하거나 다시 로그인해 주세요.");
            }

            AppLogger.Info(
                "SessionRefresh",
                $"업무포털: 화면은 열려 있으나 공식 연장 성공을 확인하지 못했습니다. 상태={state ?? "null"}");
            return new SessionSystemResult(
                systemName,
                SessionSystemState.Failed,
                $"업무포털 공식 연장 확인 실패: {state ?? "null"}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            AppLogger.Error("SessionRefresh", "업무포털: 세션 상태 확인 실패", exception);
            return new SessionSystemResult(systemName, SessionSystemState.Failed, "업무포털 상태를 확인하지 못했습니다.");
        }
    }

    private async Task<SessionSystemResult> ExtendApplicationSessionAsync(
        IReadOnlyCollection<DevToolsTarget> targets,
        string systemName,
        string domain,
        CancellationToken cancellationToken)
    {
        var isNice = string.Equals(domain, _educationOffice.NiceDomain, StringComparison.OrdinalIgnoreCase);
        var matchingTargets = targets
            .Where(target => target.Type == "page"
                && target.Url.Contains(domain, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var target = isNice
            ? matchingTargets.FirstOrDefault(target => !target.Url.Contains(
                "/executeNeisLogout.do",
                StringComparison.OrdinalIgnoreCase)) ?? matchingTargets.FirstOrDefault()
            : matchingTargets.FirstOrDefault();
        if (target is null)
        {
            AppLogger.Info("SessionRefresh", $"{systemName}: 열린 화면이 없어 확인을 건너뜁니다.");
            return new SessionSystemResult(systemName, SessionSystemState.Missing, $"{systemName} 화면이 열려 있지 않습니다.");
        }

        try
        {
            await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, cancellationToken);
            await session.ResumeBackgroundPageAsync(cancellationToken);
            if (isNice)
            {
                if (await TryCloseVisibleNiceSecurityShutdownDialogAsync(session, cancellationToken))
                {
                    await LogNiceSessionDiagnosticsAsync(session, cancellationToken);
                    AppLogger.Info(
                        "SessionRefresh",
                        "나이스 세션 종료 안내창을 닫고 세션 확인을 중단합니다.");
                    return new SessionSystemResult(
                        systemName,
                        SessionSystemState.Expired,
                        "나이스 서버 세션이 종료되었습니다. 브라우저에서 나이스에 다시 로그인해 주세요.");
                }

                if (await session.EvaluateBooleanAsync(NiceLoggedOutExpression(), cancellationToken: cancellationToken))
                {
                    AppLogger.Info("SessionRefresh", "나이스: 로그아웃 화면을 확인했습니다.");
                    return new SessionSystemResult(
                        systemName,
                        SessionSystemState.Expired,
                        "나이스가 로그아웃되었습니다. 브라우저에서 나이스에 다시 로그인해 주세요.");
                }

                var niceExtensionResult = await session.EvaluateStringAsync(
                    NiceServerSessionExtensionScript(),
                    cancellationToken);
                await LogNiceSessionDiagnosticsAsync(session, cancellationToken);
                if (NiceSessionFailurePolicy.FromResult(niceExtensionResult) is { } niceFailure)
                {
                    AppLogger.Info("SessionRefresh", $"나이스: 사용연장을 확인하지 못해 복구가 필요합니다. 상태={niceExtensionResult}");
                    return niceFailure;
                }
                if (string.Equals(niceExtensionResult, "Y", StringComparison.Ordinal))
                {
                    AppLogger.Info(
                        "SessionRefresh",
                        "나이스: 서버 세션 연장 응답 Y를 확인하고 화면 타이머를 초기화했습니다.");
                    return new SessionSystemResult(systemName, SessionSystemState.Healthy, "나이스 세션 연장 성공");
                }

                if (string.Equals(niceExtensionResult, "Y_RECENT", StringComparison.Ordinal))
                {
                    AppLogger.Info("SessionRefresh", "나이스: 최근 10분 안에 서버 세션 연장 응답 Y를 확인했습니다.");
                    return new SessionSystemResult(systemName, SessionSystemState.Healthy, "나이스 최근 연장 성공");
                }

                if (string.Equals(niceExtensionResult, "N", StringComparison.Ordinal))
                {
                    AppLogger.Info("SessionRefresh", "나이스: 세션 DB 없음(N) 상태를 확인했습니다. 실제 응답 시각과 요청 번호는 진단 기록을 참조합니다.");
                    return new SessionSystemResult(
                        systemName,
                        SessionSystemState.Expired,
                        "나이스 서버 세션 DB가 유효하지 않습니다. 브라우저에서 나이스에 다시 로그인해 주세요.");
                }

                if (string.Equals(niceExtensionResult, "STARTED", StringComparison.Ordinal)
                    || string.Equals(niceExtensionResult, "IN_FLIGHT", StringComparison.Ordinal)
                    || string.Equals(niceExtensionResult, "LEGACY_IN_FLIGHT", StringComparison.Ordinal))
                {
                    AppLogger.Info(
                        "SessionRefresh",
                        $"나이스: 서버 세션 연장 요청을 처리 중입니다. 상태={niceExtensionResult}");
                    return new SessionSystemResult(systemName, SessionSystemState.Pending, $"나이스 연장 요청 {niceExtensionResult}");
                }

                if (string.Equals(niceExtensionResult, "AUTH_RESPONSE", StringComparison.Ordinal))
                {
                    var loggedOut = await session.EvaluateBooleanAsync(
                        NiceLoggedOutExpression(),
                        cancellationToken: cancellationToken);
                    AppLogger.Info(
                        "SessionRefresh",
                        loggedOut
                            ? "나이스: 연장 요청에서 인증 화면 응답 후 로그아웃 화면을 다시 확인했습니다."
                            : "나이스: 연장 요청이 로그인 HTML 또는 인증 응답을 반환했으나 현재 화면에서는 로그아웃을 확정하지 못했습니다.");
                    return new SessionSystemResult(
                        systemName,
                        loggedOut ? SessionSystemState.Expired : SessionSystemState.Failed,
                        loggedOut
                            ? "나이스가 로그아웃되었습니다. 브라우저에서 나이스에 다시 로그인해 주세요."
                            : "나이스 연장 요청에서 인증 응답이 반환되었습니다. 로그인 상태를 확인해 주세요.");
                }

                AppLogger.Info(
                    "SessionRefresh",
                    $"나이스: 서버 세션 연장에 실패해 1분 뒤 다시 시도합니다. 상태={niceExtensionResult ?? "null"}");
                return new SessionSystemResult(systemName, SessionSystemState.Failed, $"나이스 연장 실패: {niceExtensionResult ?? "null"}");
            }

            var edufineState = await ReadEdufineSessionStateAsync(session, cancellationToken);
            if (edufineState.VisibleShutdown)
            {
                await LogEdufineSessionDiagnosticsAsync(session, cancellationToken);
                AppLogger.Info("SessionRefresh", "K-에듀파인: 화면에 표시된 사용시간 종료 안내를 확인했습니다.");
                return new SessionSystemResult(
                    systemName,
                    SessionSystemState.Expired,
                    "K-에듀파인 사용시간이 종료되었습니다. 브라우저에서 K-에듀파인에 다시 로그인해 주세요.");
            }

            var confirmZeroTimer = edufineState.RemainingSeconds == 0;
            if (confirmZeroTimer)
                AppLogger.Info("SessionRefresh", "K-에듀파인: 표시 시간이 0:00이므로 이전 성공 기록 대신 서버 상태를 새로 확인합니다.");
            var edufineExtensionResult = await session.EvaluateStringAsync(
                EdufineServerSessionCheckScript(confirmZeroTimer),
                cancellationToken);
            await LogEdufineSessionDiagnosticsAsync(session, cancellationToken);
            if (edufineExtensionResult is "Y" or "Y_RECENT")
            {
                var confirmed = await ReadEdufineSessionStateAsync(session, cancellationToken);
                if (confirmed.VisibleShutdown)
                    return new SessionSystemResult(systemName, SessionSystemState.Expired,
                        "K-에듀파인 화면에 사용시간 종료 안내가 표시되었습니다. 직접 다시 로그인해 주세요.");
                if (confirmed.RemainingSeconds is not > 0 && confirmed.InternalRemainingSeconds is not > 0)
                {
                    AppLogger.Info("SessionRefresh", "K-에듀파인: 서버 생존 응답은 확인했지만 사용시간 복구를 확인하지 못했습니다.");
                    return new SessionSystemResult(systemName, SessionSystemState.Failed,
                        "K-에듀파인 서버는 응답했지만 사용시간을 확인하지 못했습니다. 열린 화면을 확인해 주세요.");
                }
                AppLogger.Info(
                    "SessionRefresh",
                    edufineExtensionResult == "Y"
                        ? "K-에듀파인: 서버 생존 응답 Y와 사용시간 복구를 확인했습니다."
                        : "K-에듀파인: 최근 5분 안의 서버 생존 응답 Y와 남은 사용시간을 확인했습니다.");
                return new SessionSystemResult(systemName, SessionSystemState.Healthy, "K-에듀파인 세션 연장 성공");
            }

            if (edufineExtensionResult is "Y_RESET_UNAVAILABLE" or "Y_RESET_FAILED" or "Y_RESET_UNCONFIRMED" or "Y_TIMER_UNAVAILABLE")
            {
                AppLogger.Info("SessionRefresh", $"K-에듀파인: 서버 생존 응답 Y 이후 사용시간 초기화를 확인하지 못했습니다. 상태={edufineExtensionResult}");
                return new SessionSystemResult(systemName, SessionSystemState.Failed,
                    "K-에듀파인 서버는 응답했지만 사용시간 초기화를 확인하지 못했습니다. 열린 화면을 확인해 주세요.");
            }

            if (string.Equals(edufineExtensionResult, "N", StringComparison.Ordinal))
            {
                AppLogger.Info("SessionRefresh", "K-에듀파인: sessionCheck가 서버 세션 종료를 반환했습니다.");
                return new SessionSystemResult(
                    systemName,
                    SessionSystemState.Expired,
                    "K-에듀파인 서버 세션이 종료되었습니다. 브라우저에서 K-에듀파인에 다시 로그인해 주세요.");
            }

            if (string.Equals(edufineExtensionResult, "STARTED", StringComparison.Ordinal)
                || string.Equals(edufineExtensionResult, "IN_FLIGHT", StringComparison.Ordinal)
                || string.Equals(edufineExtensionResult, "LEGACY_IN_FLIGHT", StringComparison.Ordinal)
                || string.Equals(edufineExtensionResult, "LEGACY_V3_IN_FLIGHT", StringComparison.Ordinal))
            {
                AppLogger.Info(
                    "SessionRefresh",
                    $"K-에듀파인: 공식 sessionCheck 요청을 처리 중입니다. 상태={edufineExtensionResult}");
                return new SessionSystemResult(systemName, SessionSystemState.Pending, $"K-에듀파인 연장 요청 {edufineExtensionResult}");
            }

            if (string.Equals(edufineExtensionResult, "RECOVERY_REQUIRED", StringComparison.Ordinal)
                || string.Equals(edufineExtensionResult, "LEGACY_IN_FLIGHT_STALE", StringComparison.Ordinal)
                || string.Equals(edufineExtensionResult, "LEGACY_V3_RECOVERY_REQUIRED", StringComparison.Ordinal)
                || string.Equals(edufineExtensionResult, "OWNERSHIP_UNCONFIRMED", StringComparison.Ordinal))
            {
                AppLogger.Info(
                    "SessionRefresh",
                    string.Equals(edufineExtensionResult, "OWNERSHIP_UNCONFIRMED", StringComparison.Ordinal)
                        ? "K-에듀파인: 공식 sessionCheck 요청에 요청 식별자가 적용됐는지 확인할 수 없어 자동 재전송을 중단했습니다."
                        : string.Equals(edufineExtensionResult, "LEGACY_V3_RECOVERY_REQUIRED", StringComparison.Ordinal)
                            ? "K-에듀파인: 이전 V3 sessionCheck 요청의 종료를 확인할 수 없어 V4 요청을 중단했습니다."
                        : string.Equals(edufineExtensionResult, "LEGACY_IN_FLIGHT_STALE", StringComparison.Ordinal)
                            ? "K-에듀파인: 이전 V2 sessionCheck 요청이 5분 넘게 끝나지 않아 새 요청을 중단했습니다."
                            : "K-에듀파인: 공식 sessionCheck 요청이 5분 넘게 끝나지 않아 종료 여부를 확인할 수 없습니다. 자동 재전송을 중단했습니다.");
                return new SessionSystemResult(
                    systemName,
                    SessionSystemState.Failed,
                    string.Equals(edufineExtensionResult, "LEGACY_V3_RECOVERY_REQUIRED", StringComparison.Ordinal)
                        ? "이전 테스트본의 K-에듀파인 확인 상태가 남아 있습니다. K-에듀파인 화면을 새로고침한 뒤 다시 연결해 주세요."
                        : "K-에듀파인 연장 요청의 종료를 확인할 수 없습니다. K-에듀파인 화면을 새로고침한 뒤 다시 연결해 주세요. 로그인 화면이 나오면 직접 로그인해 주세요.");
            }

            AppLogger.Info(
                "SessionRefresh",
                $"K-에듀파인: 서버 세션 확인에 실패해 1분 뒤 다시 확인합니다. 상태={edufineExtensionResult ?? "null"}");
            return new SessionSystemResult(systemName, SessionSystemState.Failed, $"K-에듀파인 연장 실패: {edufineExtensionResult ?? "null"}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            AppLogger.Error("SessionRefresh", $"{systemName}: 세션 확인 실패", exception);
            return new SessionSystemResult(systemName, SessionSystemState.Failed, $"{systemName} 상태를 확인하지 못했습니다.");
        }
    }

    private static async Task LogNiceSessionDiagnosticsAsync(DevToolsSession session, CancellationToken cancellationToken)
    {
        try
        {
            var json = await session.EvaluateStringAsync(NiceSessionDiagnostics.Script(), cancellationToken);
            AppLogger.Info("NiceSessionDiagnostic", NiceSessionDiagnostics.Format(json));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            AppLogger.Info("NiceSessionDiagnostic", "{\"schema\":1,\"status\":\"UNAVAILABLE\"}");
        }
    }

    private static async Task LogEdufineSessionDiagnosticsAsync(DevToolsSession session, CancellationToken cancellationToken)
    {
        try
        {
            var json = await session.EvaluateStringAsync(EdufineSessionDiagnostics.Script(), cancellationToken);
            AppLogger.Info("SessionDiagnostic", EdufineSessionDiagnostics.Format(json));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Diagnostic collection must not change a successful renewal or expose errors from the page.
            AppLogger.Info("SessionDiagnostic", "{\"schema\":1,\"status\":\"UNAVAILABLE\"}");
        }
    }

    private static string PortalSessionStateScript()
    {
        return """
            (()=>{
              if(document.readyState!=='complete')return 'LOADING';
              const visible=element=>{
                if(!element||element.hidden||element.getAttribute?.('aria-hidden')==='true')return false;
                const style=globalThis.getComputedStyle?.(element);
                return !style||(style.display!=='none'&&style.visibility!=='hidden');
              };
              const visibleText=current=>{
                let text=String(current.body?.innerText||'');
                for(const frame of current.querySelectorAll?.('iframe,frame')||[]){
                  try{if(visible(frame)&&frame.contentDocument)text+=' '+visibleText(frame.contentDocument)}catch{}
                }
                return text;
              };
              const normalized=visibleText(document).replace(/\s+/g,'');
              if(normalized.includes('업무포털을로그아웃하였습니다'))return 'LOGGED_OUT';

              const stateKey='__oneClickPortalOfficialKeepAliveV1';
              const endpoint='/bpm_lgn_lg00_102.do';
              const now=Date.now();
              const state=globalThis[stateKey]||(globalThis[stateKey]={
                inFlight:false,startedAt:0,completedAt:0,result:null,reported:false
              });
              if(state.inFlight){
                if(now-state.startedAt<=15*1000)return 'IN_FLIGHT';
                state.recoveryRequired=true;
                return 'RECOVERY_REQUIRED';
              }
              if(state.recoveryRequired)return 'RECOVERY_REQUIRED';
              if(state.completedAt&&state.result){
                if(!state.reported){state.reported=true;return state.result;}
                if(state.result==='HTTP_OK_OFFICIAL_CLICK'&&now-state.completedAt<10*60*1000)
                  return 'HTTP_OK_RECENT';
                if(now-state.completedAt<60*1000)return state.result;
              }

              const button=[...document.querySelectorAll('button.btn.btn-refresh[title="세션 시간 초기화"]')]
                .find(visible);
              if(!button)return 'OFFICIAL_BUTTON_NOT_VISIBLE';
              const jquery=globalThis.jQuery||globalThis.$;
              if(typeof jquery!=='function'||typeof jquery(document)?.on!=='function')return 'NO_JQUERY';
              if(!globalThis.__oneClickPortalAjaxObserverV1){
                jquery(document).on('ajaxComplete.oneClickPortalKeepAlive',(event,xhr,settings)=>{
                  const current=globalThis[stateKey];
                  const requestPath=String(settings?.url||'').split('?')[0]
                    .replace(/^https?:\/\/[^/]+/i,'');
                  if(!current?.inFlight||requestPath!==endpoint)return;
                  const status=Number(xhr?.status||0);
                  current.inFlight=false;
                  current.recoveryRequired=false;
                  current.completedAt=Date.now();
                  current.result=status>=200&&status<300
                    ?'HTTP_OK_OFFICIAL_CLICK'
                    :status>0?`HTTP_${status}`:'NETWORK_ERROR';
                  current.reported=false;
                });
                globalThis.__oneClickPortalAjaxObserverV1=true;
              }
              state.inFlight=true;
              state.startedAt=now;
              state.completedAt=0;
              state.result=null;
              state.reported=false;
              state.recoveryRequired=false;
              try{button.click();return 'STARTED';}
              catch{
                state.inFlight=false;
                state.completedAt=now;
                state.result='CLICK_EXCEPTION';
                return state.result;
              }
            })()
            """;
    }

    private static string NiceLoggedOutExpression()
    {
        return """
            (()=>{
              const path=String(location.pathname||'').toLowerCase();
              const normalized=String(document.body?.innerText||document.body?.textContent||'')
                .replace(/\s+/g,'');
              return path.endsWith('/executeneislogout.do')
                ||normalized.includes('나이스를로그아웃하였습니다');
            })()
            """;
    }

    private static string NiceServerSessionExtensionScript()
    {
        return """
            (()=>{
              const stateKey='__oneClickNiceServerKeepAliveV3';
              const successIntervalMs=10*60*1000;
              const retryIntervalMs=60*1000;
              const staleRequestMs=2*60*1000;
              const now=Date.now();
              const getState=()=>{
                const state=globalThis[stateKey]||(globalThis[stateKey]={
                  inFlight:false,startedAt:0,completedAt:0,result:null,reported:false,
                  request:null,legacyImported:false
                });
                for(const key of ['requestSequence','requestId','bindingSequence']){
                  if(!Number.isSafeInteger(state[key])||state[key]<0)state[key]=0;
                }
                return state;
              };
              const state=getState();
              if(state.result==='N'||state.serverResult==='N')state.terminalN=true;
              const mainApp=()=>globalThis.window?.voMainApp;
              const appUsable=app=>!!app&&app.disposed!==true;
              const readRemaining=app=>{
                try{
                  const output=app?.lookup?.('optTime');
                  const text=String(output?.value??output?.text??'').trim();
                  const korean=/^(\d+)\s*분\s*(\d{1,2})\s*초$/.exec(text);
                  const clock=/^(\d+):(\d{2})$/.exec(text);
                  const match=korean||clock;
                  if(!match||Number(match[2])>=60)return null;
                  const remaining=Number(match[1])*60+Number(match[2]);
                  return Number.isSafeInteger(remaining)&&remaining>=0?remaining:null;
                }catch{return null;}
              };
              const diagnostic=(code,remaining=readRemaining(mainApp()))=>{
                const allowed=['BINDING_INSTALLED','BINDING_REPAIRED','BINDING_FAILED',
                  'REQUEST_START','RESPONSE_Y','RESPONSE_N','RESPONSE_ERROR',
                  'TIMER_RESET_OK','TIMER_RESET_UNAVAILABLE','TIMER_RESET_FAILED',
                  'TIMER_RESET_UNCONFIRMED','REQUEST_NOT_TRACKED'];
                if(!allowed.includes(code))return;
                const events=Array.isArray(state.diagnosticEvents)?state.diagnosticEvents:[];
                state.diagnosticEvents=events.filter(event=>event&&allowed.includes(event.code)
                  &&Number.isSafeInteger(event.at)&&event.at>=0
                  &&(event.remaining===null||(Number.isSafeInteger(event.remaining)&&event.remaining>=0))
                  &&Number.isSafeInteger(event.requestId)&&event.requestId>=0)
                  .map(({at,code,remaining,requestId})=>({at,code,remaining,requestId})).slice(-15);
                state.diagnosticEvents.push({at:Math.max(0,Math.trunc(Date.now())),code,
                  remaining:Number.isSafeInteger(remaining)&&remaining>=0?remaining:null,
                  requestId:state.requestId});
              };
              const resetTimer=()=>{
                const app=mainApp();
                state.timerResetAt=Math.max(0,Math.trunc(Date.now()));
                state.timerResetApp=null;
                let result='Y_RESET_UNAVAILABLE';
                try{
                  if(appUsable(app)&&typeof app.hasAppMethod==='function'
                    &&typeof app.callAppMethod==='function'&&app.hasAppMethod('setSessionTimerInit')){
                    app.callAppMethod('setSessionTimerInit');
                    const remaining=readRemaining(app);
                    let configured=null;
                    try{
                      const minutes=app.lookup?.('dmUserInfoSub')?.getValue?.('logSesnTime');
                      if((typeof minutes==='number'||typeof minutes==='string')&&String(minutes).trim()!==''){
                        const seconds=Number(minutes)*60;
                        if(Number.isSafeInteger(seconds)&&seconds>0)configured=seconds;
                      }
                    }catch{}
                    result=app===mainApp()&&appUsable(app)&&remaining>0&&configured!==null
                      &&remaining<=configured&&remaining>=configured-2?'Y':'Y_RESET_UNCONFIRMED';
                    if(result==='Y')state.timerResetApp=app;
                  }
                }catch{result='Y_RESET_FAILED';}
                state.timerResetResult=result;
                diagnostic(result==='Y'?'TIMER_RESET_OK':'TIMER_'+result.replace('Y_',''));
                return result;
              };
              const jquery=globalThis.jQuery||globalThis.$;
              const previous=jquery?.__oneClickAjaxPolicyV4;
              const bindingHealthy=()=>!!jquery&&previous?.revision===4
                &&jquery.ajax===previous.wrapper&&jquery.__oneClickAjaxWrapperV3===previous.wrapper;
              let policy=previous;
              if(!bindingHealthy()){
                state.wrapperInstalled=false;
                let originalAjax=null;
                const current=jquery?.ajax;
                if(typeof current==='function'){
                  if(previous?.revision===4){
                    // Only a known direct original can replace our wrapper safely.
                    // An unknown outer wrapper may still delegate to ours; preserve it.
                    if(current===previous.originalAjax)originalAjax=current;
                    else if(current===previous.wrapper)originalAjax=previous.originalAjax;
                  }else{
                    const originalV3=jquery.__oneClickOriginalAjaxV3;
                    const originalV2=jquery.__oneClickOriginalAjaxV2;
                    const source=Function.prototype.toString.call(current);
                    const legacyV3=typeof originalV3==='function'
                      &&source.includes('legacyState=globalThis.__oneClickNiceServerKeepAliveV2')
                      &&source.includes('const pendingState=shared.inFlight')
                      &&source.includes('recordSuccess');
                    const legacyV2=typeof originalV2==='function'&&!originalV3
                      &&source.includes('canResetTimer')
                      &&source.includes('if(shared.inFlight)return shared.request')
                      &&source.includes('/sessionExtension.do');
                    if(current===originalV3||current===originalV2)originalAjax=current;
                    else if(legacyV3)originalAjax=originalV3;
                    else if(legacyV2)originalAjax=originalV2;
                    else if(!originalV3&&!originalV2)originalAjax=current;
                  }
                }
                if(typeof originalAjax==='function'){
                  const epoch=++state.bindingSequence;
                  const wrapper=function(first,second){
                    const settings=typeof first==='string'
                      ?Object.assign({},second||{},{url:first}):Object.assign({},first||{});
                    let sessionRequest=false;
                    try{
                      const parsed=new URL(String(settings.url||''),globalThis.location?.href);
                      sessionRequest=parsed.origin===globalThis.location?.origin&&parsed.pathname==='/sessionExtension.do';
                    }catch{}
                    if(!sessionRequest)
                      return originalAjax.apply(this,arguments);
                    const userSuccess=settings.success,userError=settings.error,userComplete=settings.complete;
                    const context=settings.context||settings;
                    const callCallbacks=(callbacks,args)=>{
                      if(Array.isArray(callbacks)){
                        for(const callback of callbacks)callCallbacks(callback,args);
                      }else if(typeof callbacks==='function'){
                        try{callbacks.apply(context,args);}catch{}
                      }
                    };
                    const classifyFailure=(xhr,textStatus)=>{
                      const reason=String(textStatus||'').toLowerCase();
                      if(reason==='timeout')return 'REQUEST_TIMEOUT';
                      if(reason==='abort')return 'REQUEST_ABORTED';
                      const status=Number(xhr?.status||0);
                      return Number.isInteger(status)&&status>0&&status<=599?'HTTP_'+status:'NETWORK_ERROR';
                    };
                    const shared=getState();
                    const legacy=globalThis.__oneClickNiceServerKeepAliveV2;
                    const pending=shared.inFlight?shared:(legacy?.inFlight?legacy:null);
                    if(pending){
                      pending.request?.done?.((data,textStatus,xhr)=>{
                        callCallbacks(userSuccess,[data,textStatus,xhr]);
                        callCallbacks(userComplete,[xhr,textStatus]);
                      });
                      pending.request?.fail?.((xhr,textStatus,errorThrown)=>{
                        callCallbacks(userError,[xhr,textStatus,errorThrown]);
                        callCallbacks(userComplete,[xhr,textStatus]);
                      });
                      return pending.request;
                    }
                    let finished=false;
                    const requestId=++shared.requestSequence;
                    const finish=result=>{
                      if(finished)return;
                      finished=true;
                      if(getState()!==shared||!shared.inFlight||shared.requestId!==requestId
                        ||shared.activeRequestId!==requestId||shared.requestEpoch!==epoch)return;
                      shared.inFlight=false;
                      shared.activeRequestId=0;
                      shared.serverResult=result;
                      if(result==='N')shared.terminalN=true;
                      shared.result=shared.terminalN?'N':result;
                      shared.completedAt=Date.now();
                      shared.reported=false;
                      shared.request=null;
                      shared.responseEpoch=epoch;
                      shared.timerResetResult=null;
                      shared.timerResetAt=0;
                      shared.timerResetApp=null;
                      diagnostic(result==='Y'?'RESPONSE_Y':result==='N'?'RESPONSE_N':'RESPONSE_ERROR');
                      if(result==='Y'&&!shared.terminalN)shared.result=resetTimer();
                    };
                    shared.inFlight=true;
                    shared.startedAt=Date.now();
                    shared.completedAt=0;
                    if(!shared.terminalN){shared.result=null;shared.serverResult=null;}
                    shared.reported=false;
                    shared.requestId=requestId;
                    shared.activeRequestId=requestId;
                    shared.requestEpoch=epoch;
                    shared.ownerSource=settings.__oneClickSource==='program'?'program':'site';
                    diagnostic('REQUEST_START');
                    const recordSuccess=result=>{
                      const raw=String(result??'').trim();
                      let normalized=raw;
                      try{const parsed=JSON.parse(raw);if(typeof parsed==='string')normalized=parsed.trim();}catch{}
                      finish(normalized==='Y'||normalized==='N'?normalized
                        :(/<!doctype|<html|로그인|login/i.test(raw)?'AUTH_RESPONSE':'UNEXPECTED_RESPONSE'));
                    };
                    settings.success=function(result,...rest){
                      recordSuccess(result);callCallbacks(userSuccess,[result,...rest]);
                    };
                    settings.error=function(...args){
                      finish(classifyFailure(args[0],args[1]));callCallbacks(userError,args);
                    };
                    settings.complete=function(...args){callCallbacks(userComplete,args);};
                    try{
                      const request=originalAjax.call(this,settings);
                      if(shared.inFlight&&shared.activeRequestId===requestId)shared.request=request;
                      request?.done?.(recordSuccess);
                      request?.fail?.((xhr,textStatus)=>finish(classifyFailure(xhr,textStatus)));
                      return request;
                    }catch{finish('REQUEST_EXCEPTION');return null;}
                  };
                  const repaired=!!previous||!!jquery.__oneClickOriginalAjaxV3||!!jquery.__oneClickOriginalAjaxV2;
                  const bindingKeys=['ajax','__oneClickAjaxPolicyV4','__oneClickAjaxWrapperV3','__oneClickOriginalAjaxV3'];
                  const bindingDescriptors=bindingKeys.map(key=>Object.getOwnPropertyDescriptor(jquery,key));
                  try{
                    jquery.ajax=wrapper;
                    if(jquery.ajax===wrapper){
                      policy={revision:4,epoch,wrapper,originalAjax};
                      jquery.__oneClickAjaxPolicyV4=policy;
                      jquery.__oneClickAjaxWrapperV3=wrapper;
                      jquery.__oneClickOriginalAjaxV3=originalAjax;
                    }
                  }catch{}
                  state.wrapperInstalled=jquery.ajax===wrapper&&jquery.__oneClickAjaxPolicyV4===policy
                    &&jquery.__oneClickAjaxWrapperV3===wrapper;
                  if(!state.wrapperInstalled){
                    for(let index=bindingKeys.length-1;index>=0;index--){
                      try{
                        if(bindingDescriptors[index])Object.defineProperty(jquery,bindingKeys[index],bindingDescriptors[index]);
                        else delete jquery[bindingKeys[index]];
                      }catch{}
                    }
                  }
                  state.wrapperRepaired=state.wrapperInstalled&&repaired;
                  diagnostic(state.wrapperInstalled?(repaired?'BINDING_REPAIRED':'BINDING_INSTALLED'):'BINDING_FAILED');
                }else diagnostic('BINDING_FAILED');
              }else state.wrapperInstalled=true;

              const legacy=globalThis.__oneClickNiceServerKeepAliveV2;
              if(legacy&&!state.legacyImported){
                if(legacy.inFlight){
                  if(!state.wrapperInstalled)return typeof jquery?.ajax==='function'?'BINDING_UNAVAILABLE':'NO_JQUERY';
                  return now-Number(legacy.startedAt||now)>staleRequestMs?'LEGACY_IN_FLIGHT_STALE':'LEGACY_IN_FLIGHT';
                }
                state.legacyImported=true;
                if(legacy.completedAt&&legacy.result){
                  state.completedAt=Number(legacy.completedAt);
                  state.result=legacy.result==='Y'||legacy.result==='N'?legacy.result:'UNEXPECTED_RESPONSE';
                  state.serverResult=state.result;
                  if(state.result==='N')state.terminalN=true;
                  state.reported=Boolean(legacy.reported);
                  state.responseEpoch=0;
                }
              }
              // A server N remains terminal even when timer or binding verification fails.
              if(state.terminalN||state.result==='N'||state.serverResult==='N')return 'N';
              if(!state.wrapperInstalled)return typeof jquery?.ajax==='function'?'BINDING_UNAVAILABLE':'NO_JQUERY';
              if(state.inFlight){
                if(now-state.startedAt<=staleRequestMs)return 'IN_FLIGHT';
                const request=state.request;
                if(typeof request?.abort!=='function')return 'IN_FLIGHT_STALE';
                try{request.abort('timeout');}catch{return 'IN_FLIGHT_STALE';}
                if(state.inFlight){
                  const settled=request.state?.();
                  if(settled!=='rejected'&&settled!=='resolved')return 'IN_FLIGHT_STALE';
                  state.inFlight=false;state.activeRequestId=0;state.request=null;
                  state.result='REQUEST_TIMEOUT';state.serverResult='REQUEST_TIMEOUT';
                  state.completedAt=now;state.reported=false;
                  diagnostic('RESPONSE_ERROR');
                }
              }
              if(state.completedAt&&state.result){
                if(state.result==='Y'){
                  const owned=state.responseEpoch===policy.epoch;
                  const appUnchanged=appUsable(state.timerResetApp)&&state.timerResetApp===mainApp();
                  if(owned&&appUnchanged&&state.timerResetResult==='Y'&&readRemaining(mainApp())>0){
                    if(now>=state.completedAt&&now-state.completedAt<successIntervalMs){
                      if(!state.reported){state.reported=true;return 'Y';}
                      return 'Y_RECENT';
                    }
                  }else if(owned&&appUnchanged){
                    state.result='Y_RESET_UNCONFIRMED';state.timerResetResult=state.result;
                    state.reported=false;diagnostic('TIMER_RESET_UNCONFIRMED');
                  }
                  // Upgrade, repaired bindings and replaced apps require a new owned response.
                }
                if(state.result!=='Y'&&state.responseEpoch===policy.epoch){
                  if(!state.reported){state.reported=true;return state.result;}
                  if(now>=state.completedAt&&now-state.completedAt<retryIntervalMs)return state.result;
                }
              }
              const previousSequence=state.requestSequence;
              jquery.ajax({async:true,timeout:staleRequestMs,dataType:'text',type:'post',
                url:'/sessionExtension.do',__oneClickSource:'program'});
              if(state.requestSequence<=previousSequence){
                diagnostic('REQUEST_NOT_TRACKED');return 'REQUEST_NOT_TRACKED';
              }
              if(jquery.ajax!==policy.wrapper){
                state.wrapperInstalled=false;diagnostic('BINDING_FAILED');return 'BINDING_UNAVAILABLE';
              }
              return state.inFlight?'STARTED':(state.result||'REQUEST_EXCEPTION');
            })()
            """;
    }

    private static async Task<EdufineSessionState> ReadEdufineSessionStateAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        var json = await session.EvaluateStringAsync(EdufineSessionStateScript(), cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new EdufineSessionState(null, false, null, false, null);
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new EdufineSessionState(
            root.TryGetProperty("remainingSeconds", out var remaining)
                && remaining.ValueKind == JsonValueKind.Number
                    ? remaining.GetInt32()
                    : null,
            root.TryGetProperty("expired", out var expired)
                && expired.ValueKind == JsonValueKind.True,
            root.TryGetProperty("timerText", out var timerText)
                && timerText.ValueKind == JsonValueKind.String
                    ? timerText.GetString()
                    : null,
            root.TryGetProperty("visibleShutdown", out var visibleShutdown)
                && visibleShutdown.ValueKind == JsonValueKind.True,
            root.TryGetProperty("internalRemainingSeconds", out var internalRemaining)
                && internalRemaining.ValueKind == JsonValueKind.Number
                    ? internalRemaining.GetDouble()
                    : null);
    }

    private static string EdufineSessionStateScript()
    {
        return """
            (()=>{
              if(document.readyState!=='complete')return JSON.stringify({
                timerText:null,remainingSeconds:null,internalRemainingSeconds:null,visibleShutdown:false,expired:false});
              const app=globalThis.nexacro?.getApplication?.()||globalThis.application;
              const topForm=app?.gv_topFrame?.form||app?.mainframe?.MainVFrameSet?.TopFrame?.form;
              const timerText=String(topForm?.divTopGrp?.form?.staUseTime?.text??'').trim();
              const parseSeconds=value=>{
                if(!/^\d+:\d{2}(?::\d{2})?$/.test(value))return null;
                const parts=value.split(':').map(part=>Number(part));
                if(parts.some(part=>!Number.isFinite(part)||part<0))return null;
                if(parts.length===2&&parts[1]<60)return parts[0]*60+parts[1];
                if(parts.length===3&&parts[1]<60&&parts[2]<60)
                  return parts[0]*3600+parts[1]*60+parts[2];
                return null;
              };
              const visibility=new Map();
              const shown=element=>{
                if(!element||element.nodeType!==1)return false;
                if(visibility.has(element))return visibility.get(element);
                const style=element.ownerDocument.defaultView.getComputedStyle(element);
                const result=!element.hidden&&element.getAttribute('aria-hidden')!=='true'
                  &&style.display!=='none'&&style.visibility!=='hidden'&&style.visibility!=='collapse'
                  &&style.opacity!=='0'&&(!element.parentElement||shown(element.parentElement));
                visibility.set(element,result);return result;
              };
              const visible=element=>{
                if(!shown(element))return false;
                const rect=element.getBoundingClientRect();
                return rect.width>0&&rect.height>0&&rect.right>0&&rect.bottom>0;
              };
              const visibleText=element=>{
                if(!shown(element)||/^(SCRIPT|STYLE|NOSCRIPT)$/.test(element.tagName))return '';
                const rect=element.getBoundingClientRect();
                if(rect.width>0&&rect.height>0&&(rect.right<=0||rect.bottom<=0))return '';
                let text='';
                for(const child of element.childNodes){
                  if(child.nodeType===3)text+=child.textContent;
                  else if(child.nodeType===1)text+=visibleText(child);
                }
                return text;
              };
              const documents=[];
              const visit=current=>{
                if(!current||current.readyState!=='complete'||documents.includes(current))return;
                documents.push(current);
                for(const frame of current.querySelectorAll?.('iframe,frame')||[]){
                  if(visible(frame)){try{visit(frame.contentDocument)}catch{}}
                }
              };
              visit(document);
              const shutdownVisible=documents.some(current=>{
                const text=visibleText(current.body).replace(/\s+/g,'');
                return text.includes('사용시간이종료되었습니다');
              });
              const remainingSeconds=parseSeconds(timerText);
              const internalRemaining=topForm?.fv_nowUseEndTime;
              const internalRemainingSeconds=typeof internalRemaining==='number'&&Number.isFinite(internalRemaining)
                ?Math.max(0,internalRemaining):null;
              return JSON.stringify({
                timerText:timerText||null,
                remainingSeconds,
                internalRemainingSeconds,
                visibleShutdown:shutdownVisible,
                expired:shutdownVisible||(remainingSeconds===0&&!(internalRemainingSeconds>0))
              });
            })()
            """;
    }

    private static string EdufineServerSessionCheckScript(bool forceCheck = false)
    {
        return $$"""
            (()=>{
              const forceCheck={{(forceCheck ? "true" : "false")}};
              const stateKey='__oneClickEdufineServerKeepAliveV4';
              const legacyV3StateKey='__oneClickEdufineServerKeepAliveV3';
              const legacyV2StateKey='__oneClickEdufineServerKeepAliveV2';
              const successIntervalMs=5*60*1000;
              const retryIntervalMs=60*1000;
              const staleRequestMs=5*60*1000;
              const now=Date.now();
              const app=globalThis.nexacro?.getApplication?.()||globalThis.application;
              const topForm=app?.gv_topFrame?.form
                ||app?.mainframe?.MainVFrameSet?.TopFrame?.form;
              if(!topForm
                ||typeof topForm.fnSessionCheck!=='function'
                ||typeof topForm.fnCallback!=='function')return 'NO_SESSION_METHOD';
              const supportedUseTime=descriptor=>descriptor?.configurable===true&&descriptor.writable===true
                &&typeof descriptor.value==='number'&&Number.isFinite(descriptor.value);
              const hasPositiveUseTime=form=>{
                const remaining=form?.fv_nowUseEndTime;
                if(typeof remaining==='number'&&Number.isFinite(remaining)&&remaining>0)return true;
                const text=String(form?.divTopGrp?.form?.staUseTime?.text||'').trim();
                if(!/^\d+:\d{2}(?::\d{2})?$/.test(text))return false;
                const parts=text.split(':').map(Number);
                return parts.slice(1).every(value=>value<60)&&parts.some(value=>value>0);
              };

              const getState=()=>{
                const state=globalThis[stateKey]||(globalThis[stateKey]={
                  inFlight:false,
                  startedAt:0,
                  completedAt:0,
                  result:null,
                  reported:false,
                  recoveryRequired:false,
                  requestSequence:0,
                  activeRequestId:0,
                  formSequence:0,
                  ownerFormToken:null,
                  ownerForm:null,
                  legacyV3Imported:false,
                  legacyV2Imported:false
                });
                state.requestSequence=Number(state.requestSequence||0);
                state.formSequence=Number(state.formSequence||0);
                return state;
              };
              const state=getState();
              if(!topForm.__oneClickSessionFormTokenV4)
                topForm.__oneClickSessionFormTokenV4='f'+String(++state.formSequence);
              const formToken=topForm.__oneClickSessionFormTokenV4;
              if(state.ownerFormToken&&state.ownerFormToken!==formToken){
                state.inFlight=false;
                state.startedAt=0;
                state.completedAt=0;
                state.result=null;
                state.reported=false;
                state.recoveryRequired=false;
                state.activeRequestId=0;
                state.legacyV3Imported=false;
                state.legacyV2Imported=false;
              }
              state.ownerFormToken=formToken;
              state.ownerForm=topForm;
              const diagnostic=(code,remaining=topForm.fv_nowUseEndTime)=>{
                const events=state.diagnosticEvents||(state.diagnosticEvents=[]);
                events.push({at:Date.now(),code,remaining:typeof remaining==='number'&&Number.isFinite(remaining)?remaining:null,
                  requestId:Number(state.activeRequestId||state.requestSequence||0)});
                if(events.length>16)events.shift();
              };
              const eventHandlers=()=>Array.isArray(topForm.ontimer?._user_handlers)
                ?topForm.ontimer._user_handlers:null;
              const officialExpiryTimer=fn=>{
                if(typeof fn!=='function')return false;
                const source=String(fn);
                return source.includes('fv_useEndCeckTimerId')&&source.includes('fv_nowUseEndTime')
                  &&source.includes('fnKillServerSession');
              };
              const timerBindingHealthy=guard=>{
                if(!guard||guard.revision!==2||topForm.TopFrame_ontimer!==guard.timerWrapper
                  ||topForm.fnResetUseEndCeckTimer!==guard.resetWrapper
                  ||typeof topForm.removeEventHandler!=='function'||typeof topForm.addEventHandler!=='function')return false;
                const handlers=eventHandlers();
                return !handlers||(handlers.filter(h=>h.handler===guard.timerWrapper&&h.target===topForm).length===1
                  &&!handlers.some(h=>h.target===topForm&&(h.handler===guard.originalTimer
                    ||(h.handler!==guard.timerWrapper&&officialExpiryTimer(h.handler)))));
              };
              const previousTiming=topForm.__oneClickTimerBaselineV3;
              let timerReinstalled=false;

              if(!timerBindingHealthy(previousTiming)
                &&typeof topForm.TopFrame_ontimer==='function'
                &&typeof topForm.fnResetUseEndCeckTimer==='function'
                &&typeof topForm.removeEventHandler==='function'
                &&typeof topForm.addEventHandler==='function'){
                const directTimers=[...new Set([
                  ...(eventHandlers()||[]).filter(h=>h.target===topForm&&officialExpiryTimer(h.handler)).map(h=>h.handler),
                  ...(officialExpiryTimer(topForm.TopFrame_ontimer)?[topForm.TopFrame_ontimer]:[])
                ])];
                const originalTimer=directTimers.length===1?directTimers[0]
                  :topForm.TopFrame_ontimer===previousTiming?.timerWrapper
                    ?previousTiming.originalTimer:topForm.TopFrame_ontimer;
                const originalReset=topForm.fnResetUseEndCeckTimer===previousTiming?.resetWrapper
                  ?previousTiming.originalReset:topForm.fnResetUseEndCeckTimer;
                const timing={revision:2,resetAt:null,resetRemaining:null,ready:false,
                  originalTimer,originalReset,lastTickAt:0,lastResetAt:0,tickCount:0,correctionCount:0,
                  lastRawRemaining:null,lastExpectedRemaining:null};
                const counterDescriptor=()=>Object.getOwnPropertyDescriptor(topForm,'fv_nowUseEndTime');
                const legacyTiming=previousTiming||topForm.__oneClickTimerBaselineV2;
                const legacyCounter=counterDescriptor();
                // A V2 reset with no subsequent official tick still owns the full
                // counter value. Carry it over before a cached Y can be reported.
                if(supportedUseTime(legacyCounter)&&legacyCounter.value>0
                  &&typeof legacyTiming?.resetAt==='number'&&Number.isFinite(legacyTiming.resetAt)
                  &&legacyTiming.resetAt>0&&legacyTiming.resetAt<=Math.round(now/1000)){
                  timing.resetAt=legacyTiming.resetAt;
                  timing.resetRemaining=legacyCounter.value;
                }
                const timer=function(obj,event){
                  // Match the official Nexacro handler, including numeric string IDs.
                  if(event.timerid!=this.fv_useEndCeckTimerId)
                    return originalTimer.apply(this,arguments);
                  const nowSeconds=Math.round(Date.now()/1000);
                  const descriptor=counterDescriptor();
                  timing.ready=supportedUseTime(descriptor);
                  timing.tickCount++;
                  timing.lastTickAt=Date.now();
                  let restore=null;
                  if(timing.resetAt!==null&&timing.resetRemaining>0
                    &&supportedUseTime(descriptor)&&descriptor.value>0){
                    const remaining=Math.max(0,Math.min(descriptor.value,
                      timing.resetRemaining-Math.max(0,nowSeconds-timing.resetAt)));
                    // The first official tick may precede every observed tick. Its private
                    // previous timestamp is unknown, so replace only its first subtraction
                    // with elapsed time since the confirmed reset. The official handler
                    // still updates that timestamp, renders the time and handles expiry.
                    let value=descriptor.value;
                    restore=()=>Object.defineProperty(this,'fv_nowUseEndTime',{...descriptor,value});
                    Object.defineProperty(this,'fv_nowUseEndTime',{
                      configurable:true,enumerable:descriptor.enumerable,
                      get:()=>value,
                      set:next=>{
                        timing.lastRawRemaining=typeof next==='number'&&Number.isFinite(next)?next:null;
                        timing.lastExpectedRemaining=remaining;
                        if(typeof next==='number'&&Number.isFinite(next)&&next!==remaining){
                          timing.correctionCount++;
                          if(next<=0&&remaining>0)diagnostic('STALE_TIMER_SUBTRACTION',next);
                        }
                        value=typeof next==='number'&&Number.isFinite(next)?remaining:next;
                        restore();restore=null;
                      }
                    });
                  }
                  // A page connected by an older app may still have its V2 wrapper.
                  // Once V3 owns a reset, V2 must not compensate the same interval.
                  if(timing.resetAt!==null&&topForm.__oneClickTimerBaselineV2)
                    topForm.__oneClickTimerBaselineV2.resetAt=null;
                  if(timing.resetAt!==null&&previousTiming)previousTiming.resetAt=null;
                  try{return originalTimer.apply(this,arguments);}
                  finally{
                    if(restore)restore();
                    if(this.fv_nowUseEndTime<=0)diagnostic('OFFICIAL_TIMER_ZERO',this.fv_nowUseEndTime);
                    timing.resetAt=null;timing.resetRemaining=null;
                  }
                };
                if(supportedUseTime(counterDescriptor())&&directTimers.length<=1){
                  const handlers=eventHandlers();
                  const known=new Set([topForm.TopFrame_ontimer,originalTimer,previousTiming?.timerWrapper,
                    previousTiming?.originalTimer,...directTimers].filter(fn=>typeof fn==='function'));
                  const toRemove=handlers?handlers.filter(h=>h.target===topForm&&known.has(h.handler))
                    .map(h=>h.handler):[topForm.TopFrame_ontimer];
                  const removed=[];
                  let removalComplete=true;
                  for(const fn of toRemove){
                    try{if(topForm.removeEventHandler('ontimer',fn,topForm)>=0)removed.push(fn);
                      else{removalComplete=false;break;} }
                    catch{removalComplete=false;break;}
                  }
                  if(removalComplete){
                    let added=-1;
                    try{added=topForm.addEventHandler('ontimer',timer,topForm);}catch{}
                    const bound=eventHandlers();
                    if(added>=0&&(!bound||(bound.filter(h=>h.handler===timer&&h.target===topForm).length===1
                      &&!bound.some(h=>h.target===topForm&&known.has(h.handler))))){
                      topForm.TopFrame_ontimer=timer;
                      topForm.fnResetUseEndCeckTimer=function(){
                        const result=originalReset.apply(this,arguments);
                        const descriptor=counterDescriptor();
                        timing.ready=supportedUseTime(descriptor);
                        timing.resetAt=timing.ready?Math.round(Date.now()/1000):null;
                        timing.resetRemaining=timing.ready?descriptor.value:null;
                        timing.lastResetAt=Date.now();
                        return result;
                      };
                      timing.timerWrapper=timer;
                      timing.resetWrapper=topForm.fnResetUseEndCeckTimer;
                      timing.ready=true;
                      topForm.__oneClickTimerBaselineV3=timing;
                      timerReinstalled=!!previousTiming;
                      diagnostic(previousTiming?'TIMER_BINDING_REPAIRED':'TIMER_BINDING_INSTALLED');
                    }else{
                      try{topForm.removeEventHandler('ontimer',timer,topForm);}catch{}
                      for(const fn of removed)try{topForm.addEventHandler('ontimer',fn,topForm);}catch{}
                      if(previousTiming)previousTiming.ready=false;
                      diagnostic('TIMER_BINDING_FAILED');
                    }
                  }else{
                    for(const fn of removed)try{topForm.addEventHandler('ontimer',fn,topForm);}catch{}
                    if(previousTiming)previousTiming.ready=false;
                    diagnostic('TIMER_BINDING_FAILED');
                  }
                }else if(previousTiming){
                  previousTiming.ready=false;
                  diagnostic('TIMER_BINDING_FAILED');
                }
              }

              const previousPolicy=topForm.__oneClickSessionPolicyV7;
              let originalGfnCallback=previousPolicy?.originalGfnCallback;
              let sessionReinstalled=false;
              if(topForm._gfnCallback!==previousPolicy?.gfnCallbackWrapper&&typeof topForm._gfnCallback==='function'){
                originalGfnCallback=topForm._gfnCallback;
                topForm.__oneClickGfnCallbackWrappedV4=true;
                topForm._gfnCallback=function(svcID,...rest){
                  let metadata=null;
                  try{
                    const service=JSON.parse(String(svcID||''));
                    if(String(service?.svcId)==='sessionCheck'
                      &&typeof service?.__oneClickFormToken==='string'
                      &&Number.isFinite(Number(service?.__oneClickRequestId))){
                      metadata={
                        formToken:service.__oneClickFormToken,
                        requestId:Number(service.__oneClickRequestId)
                      };
                    }
                  }catch{}
                  const contextKey='__oneClickCallbackContextV4';
                  const hadContext=Object.prototype.hasOwnProperty.call(this,contextKey);
                  const previousContext=this[contextKey];
                  if(metadata)this[contextKey]=metadata;
                  try{return originalGfnCallback.apply(this,[svcID,...rest]);}
                  finally{
                    if(metadata){
                      if(hadContext)this[contextKey]=previousContext;
                      else delete this[contextKey];
                    }
                  }
                };
              }

              // Marker properties can survive a site script reload. Verify the actual
              // functions before trusting either the request state or a cached success.
              if(topForm.fnSessionCheck!==previousPolicy?.sessionCheckWrapper
                ||topForm.fnCallback!==previousPolicy?.callbackWrapper
                ||topForm._gfnCallback!==previousPolicy?.gfnCallbackWrapper){
                const oldCheck=topForm.fnSessionCheck;
                const oldCheckIsWrapper=oldCheck===previousPolicy?.sessionCheckWrapper
                  ||(topForm.__oneClickOriginalSessionCheckV1&&/ownershipTagged/.test(String(oldCheck)));
                const originalSessionCheck=oldCheckIsWrapper
                  ?previousPolicy?.originalSessionCheck||topForm.__oneClickOriginalSessionCheckV1:oldCheck;
                const previousCallback=topForm.fnCallback;
                const oldCallbackIsWrapper=previousCallback===previousPolicy?.callbackWrapper
                  ||(topForm.__oneClickOriginalCallbackV1&&/callbackContext/.test(String(previousCallback)));
                const originalCallback=oldCallbackIsWrapper
                  ?previousPolicy?.originalCallback||topForm.__oneClickOriginalCallbackV1:previousCallback;
                topForm.__oneClickSessionWrappedV7=true;
                topForm.__oneClickOriginalSessionCheckV1=originalSessionCheck;
                topForm.__oneClickOriginalCallbackV1=originalCallback;

                topForm.fnSessionCheck=function(...args){
                  const shared=getState();
                  if(shared.ownerFormToken!==formToken||shared.ownerForm!==this||shared.inFlight)return;
                  const requestId=++shared.requestSequence;
                  shared.inFlight=true;
                  shared.startedAt=Date.now();
                  shared.completedAt=0;
                  shared.result=null;
                  shared.reported=false;
                  shared.recoveryRequired=false;
                  shared.activeRequestId=requestId;
                  diagnostic('REQUEST_START');
                  let ownershipTagged=false;
                  const transaction=this.transaction;
                  const hadOwnTransaction=Object.prototype.hasOwnProperty.call(this,'transaction');
                  const canCarryOwnership=typeof topForm._gfnCallback==='function'
                    &&topForm._gfnCallback===topForm.__oneClickSessionPolicyV7?.gfnCallbackWrapper;
                  if(canCarryOwnership&&typeof transaction==='function'){
                    this.transaction=function(...transactionArgs){
                      if(!ownershipTagged){
                        try{
                          const service=JSON.parse(String(transactionArgs[0]||''));
                          if(String(service?.svcId)==='sessionCheck'){
                            service.__oneClickFormToken=formToken;
                            service.__oneClickRequestId=requestId;
                            transactionArgs[0]=JSON.stringify(service);
                            ownershipTagged=true;
                          }
                        }catch{}
                      }
                      return transaction.apply(this,transactionArgs);
                    };
                  }
                  try{
                    const result=originalSessionCheck.apply(this,args);
                    if(!ownershipTagged){
                      shared.inFlight=false;
                      shared.completedAt=Date.now();
                      shared.result='OWNERSHIP_UNCONFIRMED';
                      shared.reported=false;
                      shared.recoveryRequired=true;
                    }
                    return result;
                  }catch(error){
                    if(shared.ownerFormToken===formToken&&shared.activeRequestId===requestId){
                      shared.inFlight=false;
                      shared.completedAt=Date.now();
                      shared.result='REQUEST_EXCEPTION';
                      shared.reported=false;
                    }
                    throw error;
                  }finally{
                    if(canCarryOwnership&&typeof transaction==='function'){
                      if(hadOwnTransaction)this.transaction=transaction;
                      else delete this.transaction;
                    }
                  }
                };

                topForm.fnCallback=function(svcID,errorCode,errorMsg){
                  const callbackId=String(svcID||'');
                  const callbackContext=this.__oneClickCallbackContextV4;
                  if(callbackId==='sessionCheck'&&callbackContext){
                    const shared=getState();
                    const requestId=Number(callbackContext.requestId);
                    const owned=shared.inFlight
                      &&shared.ownerForm===this
                      &&shared.ownerFormToken===formToken
                      &&callbackContext.formToken===formToken
                      &&shared.activeRequestId===requestId;
                    if(owned){
                      shared.inFlight=false;
                      shared.completedAt=Date.now();
                      shared.reported=false;
                      shared.recoveryRequired=false;
                      shared.activeRequestId=0;
                      if(Number(errorCode)===0&&String(this.fv_aliveYn)==='Y'){
                        if(typeof this.fnResetUseEndCeckTimer!=='function')shared.result='Y_RESET_UNAVAILABLE';
                        else{
                          try{
                            this.fnResetUseEndCeckTimer();
                            shared.result=!hasPositiveUseTime(this)?'Y_RESET_UNCONFIRMED'
                              :this.__oneClickTimerBaselineV3?.ready&&timerBindingHealthy(this.__oneClickTimerBaselineV3)
                                &&supportedUseTime(Object.getOwnPropertyDescriptor(this,'fv_nowUseEndTime'))
                                  ?'Y':'Y_TIMER_UNAVAILABLE';
                          }catch{shared.result='Y_RESET_FAILED';}
                        }
                      }else if(Number(errorCode)===0){
                        if(this.__oneClickTimerBaselineV3){
                          this.__oneClickTimerBaselineV3.resetAt=null;
                          this.__oneClickTimerBaselineV3.resetRemaining=null;
                        }
                        if(this.__oneClickTimerBaselineV2)this.__oneClickTimerBaselineV2.resetAt=null;
                        shared.result='N';
                      }else{
                        shared.result='ERROR_'+String(errorCode??'UNKNOWN');
                      }
                      diagnostic(shared.result==='Y'?'RESPONSE_Y':shared.result==='N'?'RESPONSE_N':'RESPONSE_ERROR');
                    }
                    return originalCallback.apply(this,arguments);
                  }
                  if(callbackId==='sessionCheck'){
                    return previousCallback.apply(this,arguments);
                  }
                  return originalCallback.apply(this,arguments);
                };
                topForm.__oneClickSessionPolicyV7={originalSessionCheck,originalCallback,originalGfnCallback,
                  sessionCheckWrapper:topForm.fnSessionCheck,callbackWrapper:topForm.fnCallback,
                  gfnCallbackWrapper:topForm._gfnCallback};
                sessionReinstalled=!!previousPolicy;
                if(sessionReinstalled)diagnostic('SESSION_BINDING_REPAIRED');
              }

              const legacyV3=globalThis[legacyV3StateKey];
              if(legacyV3&&!state.legacyV3Imported){
                const legacyV3Result=String(legacyV3.result||'');
                if(legacyV3.recoveryRequired||legacyV3Result==='OWNERSHIP_UNCONFIRMED')
                  return 'LEGACY_V3_RECOVERY_REQUIRED';
                if(legacyV3.inFlight){
                  const legacyV3StartedAt=Number(legacyV3.startedAt);
                  if(!Number.isFinite(legacyV3StartedAt)||legacyV3StartedAt<=0)
                    return 'LEGACY_V3_RECOVERY_REQUIRED';
                  return now-legacyV3StartedAt>staleRequestMs
                    ?'LEGACY_V3_RECOVERY_REQUIRED':'LEGACY_V3_IN_FLIGHT';
                }
                const legacyV3CompletedAt=Number(legacyV3.completedAt);
                const legacyV3CompletedResult=legacyV3Result==='Y'
                  ||legacyV3Result==='N'
                  ||legacyV3Result==='REQUEST_EXCEPTION'
                  ||legacyV3Result.startsWith('ERROR_');
                if(!Number.isFinite(legacyV3CompletedAt)
                  ||legacyV3CompletedAt<=0
                  ||!legacyV3CompletedResult){
                  return 'LEGACY_V3_RECOVERY_REQUIRED';
                }
                state.legacyV3Imported=true;
                state.legacyV2Imported=true;
                state.completedAt=legacyV3CompletedAt;
                state.result=legacyV3Result;
                state.reported=Boolean(legacyV3.reported);
              }

              const legacyV2=globalThis[legacyV2StateKey];
              if(!legacyV3&&legacyV2&&!state.legacyV2Imported){
                if(legacyV2.inFlight){
                  const legacyV2StartedAt=Number(legacyV2.startedAt);
                  if(!Number.isFinite(legacyV2StartedAt)||legacyV2StartedAt<=0)
                    return 'LEGACY_IN_FLIGHT_STALE';
                  return now-legacyV2StartedAt>staleRequestMs
                    ?'LEGACY_IN_FLIGHT_STALE':'LEGACY_IN_FLIGHT';
                }
                state.legacyV2Imported=true;
                if(legacyV2.completedAt&&legacyV2.result){
                  state.completedAt=Number(legacyV2.completedAt);
                  state.result=String(legacyV2.result);
                  state.reported=Boolean(legacyV2.reported);
                }
              }

              if(state.inFlight){
                if(now-state.startedAt<=staleRequestMs)return 'IN_FLIGHT';
                state.recoveryRequired=true;
                return 'RECOVERY_REQUIRED';
              }
              if(state.recoveryRequired)return state.result||'RECOVERY_REQUIRED';

              if(state.completedAt&&state.result){
                if(state.result==='N')return 'N';
                if(state.result==='Y'){
                  if(!topForm.__oneClickTimerBaselineV3?.ready||!timerBindingHealthy(topForm.__oneClickTimerBaselineV3)
                    ||!supportedUseTime(Object.getOwnPropertyDescriptor(topForm,'fv_nowUseEndTime')))
                    return 'Y_TIMER_UNAVAILABLE';
                  // A zero display requires a new official check, never an old cached Y.
                  // First observation of an old callback must obey the same freshness limit.
                  if(!forceCheck&&!timerReinstalled&&!sessionReinstalled
                    &&now-state.completedAt<successIntervalMs&&hasPositiveUseTime(topForm)){
                    if(!state.reported){state.reported=true;return 'Y';}
                    return 'Y_RECENT';
                  }
                }else{
                  if(!state.reported){state.reported=true;return state.result;}
                  if(now-state.completedAt<retryIntervalMs)return state.result;
                }
              }

              try{
                const previousSequence=state.requestSequence;
                topForm.fnSessionCheck();
                const current=getState();
                if(current.requestSequence<=previousSequence){
                  diagnostic('REQUEST_NOT_TRACKED');
                  return 'REQUEST_NOT_TRACKED';
                }
                return current.inFlight?'STARTED':(current.result||'REQUEST_EXCEPTION');
              }catch{
                return getState().result||'REQUEST_EXCEPTION';
              }
            })()
            """;
    }

    private sealed record EdufineSessionState(
        int? RemainingSeconds,
        bool Expired,
        string? TimerText,
        bool VisibleShutdown,
        double? InternalRemainingSeconds);

    private async Task<WorkflowResult> OpenNiceApplicationAsync(
        string displayName,
        string menuName,
        string dialogTitle,
        CancellationToken cancellationToken)
    {
        _reportProgress($"{displayName}: 나이스 연결 확인 중");
        var target = await EnsureApplicationTargetAsync(
            _educationOffice.NiceDomain,
            "나이스",
            "나이스",
            _educationOffice.NiceUri,
            cancellationToken);
        await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, cancellationToken);
        await WaitForNiceReadyAsync(session, cancellationToken);
        await session.ActivateTargetAsync(cancellationToken);
        await PrepareActivatedTargetForBackgroundAsync(cancellationToken);
        await TryCloseVisibleNiceNoticeDialogAsync(session, cancellationToken);

        var openDialog = await GetVisibleNiceRequestDialogAsync(session, cancellationToken);
        var orphanedCurrentDialog = false;
        if (string.Equals(openDialog, dialogTitle, StringComparison.Ordinal))
        {
            var taskTabVisible = await session.EvaluateBooleanAsync(
                NiceTaskTabSelectedExpression(menuName),
                cancellationToken: cancellationToken);
            if (taskTabVisible)
            {
                await PrepareBrowserForUserAsync(session, cancellationToken);
                return new WorkflowResult(
                    $"이미 열려 있는 {displayName} 입력 화면을 표시했습니다. 내용을 계속 입력해 주세요.",
                    ForegroundWindow: session.PresentedWindowHandle, KeepActivatedBrowser: true);
            }
            orphanedCurrentDialog = true;
        }

        if (!string.IsNullOrEmpty(openDialog))
        {
            _reportProgress($"{displayName}: 열려 있는 {openDialog} 입력창 닫는 중");
            await CloseVisibleNiceRequestDialogAsync(session, openDialog, cancellationToken);
        }

        await ResetStaleNiceTaskStateAsync(
            session,
            menuName,
            "신청",
            orphanedCurrentDialog,
            cancellationToken);

        _reportProgress($"{displayName}: {menuName} 이동 중");
        await NavigateNiceMenuToControlAsync(
            session,
            menuName,
            "신청",
            cancellationToken);

        _reportProgress($"{displayName}: 신청 입력창 준비 중");
        await OpenNiceRequestDialogAsync(
            session,
            menuName,
            dialogTitle,
            $"{menuName} 화면에서 신청 버튼을 찾지 못했습니다.",
            cancellationToken);

        await PrepareBrowserForUserAsync(session, cancellationToken);
        return new WorkflowResult(
            $"{displayName} 입력 화면을 열었습니다. 내용을 입력한 뒤 승인요청은 직접 눌러 주세요.",
            ForegroundWindow: session.PresentedWindowHandle, KeepActivatedBrowser: true);
    }
    private async Task<WorkflowResult> OpenSystemHomeAsync(
        string displayName,
        string domain,
        string portalButtonName,
        Func<DevToolsSession, CancellationToken, Task> waitUntilReady,
        CancellationToken cancellationToken)
    {
        _reportProgress($"{displayName}: 화면 준비 중");
        var portalSearchText = string.Equals(
            domain,
            _educationOffice.EdufineDomain,
            StringComparison.OrdinalIgnoreCase)
            ? "에듀파인"
            : "나이스";
        var directUri = string.Equals(
            domain,
            _educationOffice.EdufineDomain,
            StringComparison.OrdinalIgnoreCase)
            ? _educationOffice.EdufineUri
            : _educationOffice.NiceUri;
        var target = await EnsureApplicationTargetAsync(
            domain,
            portalSearchText,
            portalButtonName,
            directUri,
            cancellationToken);
        await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, cancellationToken);
        await waitUntilReady(session, cancellationToken);
        if (string.Equals(domain, _educationOffice.NiceDomain, StringComparison.OrdinalIgnoreCase))
        {
            await TryCloseVisibleNiceNoticeDialogAsync(session, cancellationToken);
        }
        else
        {
            await TryCloseVisibleEdufineNoticeAsync(session, cancellationToken);
        }
        await PrepareBrowserForUserAsync(session, cancellationToken);
        return new WorkflowResult(
            $"{displayName} 화면을 열었습니다.",
            ForegroundWindow: session.PresentedWindowHandle, KeepActivatedBrowser: true);
    }

    private async Task<WorkflowResult> OpenDraftAsync(CancellationToken cancellationToken)
    {
        _reportProgress("기안: K-에듀파인 연결 확인 중");
        var target = await EnsureApplicationTargetAsync(
            _educationOffice.EdufineDomain,
            "에듀파인",
            "K-에듀파인",
            _educationOffice.EdufineUri,
            cancellationToken);
        await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, cancellationToken);
        await WaitForEdufineReadyAsync(session, cancellationToken);
        await session.ActivateTargetAsync(cancellationToken);
        await PrepareActivatedTargetForBackgroundAsync(cancellationToken);
        await TryCloseVisibleEdufineNoticeAsync(session, cancellationToken);

        _reportProgress("기안: 업무관리로 전환 중");
        await SelectEdufineJobAsync(session, "업무관리", cancellationToken);
        await ClickEdufineTopMenuAsync(session, "문서관리", cancellationToken);

        _reportProgress("기안: 공용서식으로 이동 중");
        await ClickEdufineMegaMenuAsync(session, "공용서식", cancellationToken);
        await WaitForTextAsync(
            session,
            "표준서식(결재4인,협조4인)",
            TimeSpan.FromSeconds(20),
            cancellationToken,
            searchFrames: true);
        await Task.Delay(750, cancellationToken);

        if (!EdgeIntegrationPolicy.IsWxsClientRegistered())
        {
            throw new InvalidOperationException(
                "WXSClient가 설치되어 있지 않습니다. K-에듀파인 설치가이드에서 프로그램 설치를 완료해 주세요.");
        }

        var existingWindows = BrowserWindowFinder
            .FindVisibleWindowsByProcess("WXSClient")
            .Select(window => window.Handle)
            .ToHashSet();

        _reportProgress("기안: 표준서식 편집기 실행 중");
        var opened = await session.EvaluateBooleanAsync(
            ClickExactTextInFramesScript("표준서식(결재4인,협조4인)"),
            userGesture: true,
            cancellationToken);
        if (!opened)
        {
            throw new InvalidOperationException("표준서식(결재4인,협조4인)을 찾지 못했습니다.");
        }

        var editorWindow = await WaitForEditorWindowAsync(existingWindows, cancellationToken);
        return new WorkflowResult(
            "기안 표준서식을 열었습니다. 내용을 입력한 뒤 결재올림은 직접 눌러 주세요.",
            editorWindow);
    }

    private async Task<WorkflowResult> OpenPurchaseRequestAsync(CancellationToken cancellationToken)
    {
        _reportProgress("품의: K-에듀파인 연결 확인 중");
        var target = await EnsureApplicationTargetAsync(
            _educationOffice.EdufineDomain,
            "에듀파인",
            "K-에듀파인",
            _educationOffice.EdufineUri,
            cancellationToken);
        await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, cancellationToken);
        await WaitForEdufineReadyAsync(session, cancellationToken);
        await session.ActivateTargetAsync(cancellationToken);
        await PrepareActivatedTargetForBackgroundAsync(cancellationToken);
        await TryCloseVisibleEdufineNoticeAsync(session, cancellationToken);

        _reportProgress("품의: 학교회계로 전환 중");
        await SelectEdufineJobAsync(session, "학교회계", cancellationToken);
        await ClickEdufineTopMenuAsync(session, "사업관리", cancellationToken);

        _reportProgress("품의: 품의등록으로 이동 중");
        await ClickEdufineMegaMenuAsync(session, "품의등록", cancellationToken);
        await WaitForAllTextsAsync(
            session,
            new[] { "품의등록", "예산내역", "품목내역", "결재요청" },
            TimeSpan.FromSeconds(30),
            cancellationToken);

        await PrepareBrowserForUserAsync(session, cancellationToken);
        return new WorkflowResult(
            "품의등록 화면을 열었습니다. 내용을 입력한 뒤 결재요청은 직접 눌러 주세요.",
            ForegroundWindow: session.PresentedWindowHandle, KeepActivatedBrowser: true);
    }

    private static async Task PrepareBrowserForUserAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        try
        {
            // A tab can belong to a different browser window from the connected portal.
            // Verify native foreground and tab focus, not only CDP acknowledgements.
            await session.ActivateTargetAsync(cancellationToken);
            await session.MaximizeTargetWindowAsync(cancellationToken);
            await session.BringToFrontAsync(cancellationToken);
            await session.ConfirmForegroundWindowAsync(cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (BrowserForegroundException) { throw; }
        catch (Exception exception)
        {
            throw new BrowserForegroundException("브라우저 업무 화면을 앞으로 표시하지 못했습니다. 열린 창을 확인한 뒤 다시 눌러 주세요.", exception);
        }
    }

    private async Task PrepareActivatedTargetForBackgroundAsync(CancellationToken cancellationToken)
    {
        _prepareBrowserWindowForBackground?.Invoke();
        await Task.Delay(100, cancellationToken);
    }

    private async Task<DevToolsTarget> EnsureApplicationTargetAsync(
        string domain,
        string portalSearchText,
        string displayName,
        Uri directUri,
        CancellationToken cancellationToken)
    {
        var targets = await DevToolsDiscovery.GetTargetsAsync(_devToolsPort, cancellationToken);
        var existing = FindPageTarget(targets, domain);
        if (existing is not null)
        {
            return existing;
        }

        var portalTargets = targets
            .Where(target => target.Type is "page" or "iframe"
                && target.Url.Contains(_educationOffice.PortalDomain, StringComparison.OrdinalIgnoreCase))
            .OrderBy(target => target.Type == "page" ? 0 : 1)
            .ToList();
        var clicked = false;
        foreach (var portal in portalTargets)
        {
            try
            {
                await using var portalSession = await DevToolsSession.ConnectAsync(
                    _devToolsPort,
                    portal.Id,
                    cancellationToken);
                clicked = await portalSession.EvaluateBooleanAsync(
                    ClickPortalApplicationScript(portalSearchText),
                    userGesture: true,
                    cancellationToken);
                if (clicked)
                {
                    AppLogger.Info("Connection", $"업무포털에서 {displayName} 항목을 찾아 실행했습니다.");
                    break;
                }
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested
                && exception is InvalidOperationException or TimeoutException)
            {
                AppLogger.Info("Connection", $"업무포털의 {displayName} 항목 탐색을 계속합니다: {exception.Message}");
            }
        }

        if (clicked)
        {
            existing = await WaitForApplicationTargetAsync(
                domain,
                TimeSpan.FromSeconds(15),
                cancellationToken);
            if (existing is not null)
            {
                return existing;
            }

            AppLogger.Info("Connection", $"업무포털에서 {displayName}을 실행했지만 새 탭을 확인하지 못했습니다.");
        }
        else
        {
            AppLogger.Info("Connection", $"업무포털에서 {displayName} 항목을 찾지 못했습니다.");
        }

        _reportProgress($"{displayName}: 공식 주소로 여는 중");
        await DevToolsSession.CreateTargetAsync(_devToolsPort, directUri, cancellationToken);
        existing = await WaitForApplicationTargetAsync(
            domain,
            TimeSpan.FromSeconds(45),
            cancellationToken);
        if (existing is not null)
        {
            AppLogger.Info("Connection", $"{displayName}을 공식 주소로 열었습니다.");
            return existing;
        }

        throw new TimeoutException($"{displayName} 화면이 열리지 않았습니다. 로그인 또는 보안 프로그램 상태를 확인해 주세요.");
    }

    private async Task TryCloseVisiblePortalNoticeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CloseVisiblePortalNoticeAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            AppLogger.Info(
                "Workflow",
                $"업무포털 공지창 자동 닫기를 건너뛰고 다음 단계로 진행합니다: {exception.Message}");
        }
    }

    private async Task CloseVisiblePortalNoticeAsync(CancellationToken cancellationToken)
    {
        var targets = await DevToolsDiscovery.GetTargetsAsync(_devToolsPort, cancellationToken);
        var portalTargets = targets
            .Where(target => target.Type == "page"
                && target.Url.Contains(_educationOffice.PortalDomain, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var target in portalTargets)
        {
            await using var session = await DevToolsSession.ConnectAsync(
                _devToolsPort,
                target.Id,
                cancellationToken);
            const string noticeVisibleExpression = """
                (()=>{
                  const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
                  const visible=element=>{
                    if(!element)return false;
                    const rect=element.getBoundingClientRect();
                    const view=element.ownerDocument?.defaultView;
                    const style=view?.getComputedStyle(element);
                    return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                      &&style?.display!=='none'&&style?.visibility!=='hidden';
                  };
                  const documents=[];
                  const visit=currentDocument=>{
                    if(!currentDocument||documents.includes(currentDocument))return;
                    documents.push(currentDocument);
                    for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                      try{visit(frame.contentDocument);}catch{}
                    }
                  };
                  visit(document);
                  return documents.some(currentDocument=>{
                    const elements=[...currentDocument.querySelectorAll('label,span,div,p')];
                    const day=elements.some(element=>visible(element)&&normalize(element.textContent).includes('오늘하루 이창 열지 않기'));
                    const week=elements.some(element=>visible(element)&&normalize(element.textContent).includes('1주일동안 열지 않기'));
                    return day&&week;
                  });
                })()
                """;
            if (!await session.EvaluateBooleanAsync(
                    noticeVisibleExpression,
                    cancellationToken: cancellationToken))
            {
                continue;
            }

            AppLogger.Info("Workflow", "업무포털 공지창을 확인했습니다.");
            const string selectWeekExpression = """
                (()=>{
                  const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
                  const visible=element=>{
                    if(!element)return false;
                    const rect=element.getBoundingClientRect();
                    const view=element.ownerDocument?.defaultView;
                    const style=view?.getComputedStyle(element);
                    return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                      &&style?.display!=='none'&&style?.visibility!=='hidden';
                  };
                  const visit=currentDocument=>{
                    const elements=[...currentDocument.querySelectorAll('label,span,div,p')];
                    const week=elements
                      .filter(element=>visible(element)&&normalize(element.textContent).includes('1주일동안 열지 않기'))
                      .sort((left,right)=>left.children.length-right.children.length)[0];
                    if(week){
                      const label=week.closest('label');
                      const container=label||week.parentElement;
                      const checkbox=label?.querySelector('input[type="checkbox"]')
                        ||container?.querySelector('input[type="checkbox"],[role="checkbox"],.cl-checkbox');
                      if(checkbox){
                        const checked=checkbox.checked===true||checkbox.getAttribute?.('aria-checked')==='true'
                          ||checkbox.classList?.contains('cl-checked');
                        if(!checked)checkbox.click();
                      }else{
                        (week.closest('label,[role="checkbox"],.cl-checkbox')||week).click();
                      }
                      return true;
                    }
                    for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                      try{if(frame.contentDocument&&visit(frame.contentDocument))return true;}catch{}
                    }
                    return false;
                  };
                  return visit(document);
                })()
                """;
            var weekSelected = await session.EvaluateBooleanAsync(
                selectWeekExpression,
                userGesture: true,
                cancellationToken);
            if (!weekSelected)
            {
                AppLogger.Info("Workflow", "업무포털 공지창의 1주일 숨김 선택 항목을 찾지 못했습니다.");
            }

            await Task.Delay(150, cancellationToken);
            const string closeNoticeExpression = """
                (()=>{
                  const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
                  const visible=element=>{
                    if(!element)return false;
                    const rect=element.getBoundingClientRect();
                    const view=element.ownerDocument?.defaultView;
                    const style=view?.getComputedStyle(element);
                    return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                      &&style?.display!=='none'&&style?.visibility!=='hidden';
                  };
                  const visit=currentDocument=>{
                    const elements=[...currentDocument.querySelectorAll('label,span,div,p')];
                    const week=elements
                      .filter(element=>visible(element)&&normalize(element.textContent).includes('1주일동안 열지 않기'))
                      .sort((left,right)=>left.children.length-right.children.length)[0];
                    if(week){
                      let scope=week.closest('[role="dialog"],.modal,[class*="popup"],[class*="layer"]');
                      if(!scope){
                        for(let current=week.parentElement;current;current=current.parentElement){
                          const text=normalize(current.innerText||current.textContent);
                          if(text.includes('오늘하루 이창 열지 않기')&&text.includes('1주일동안 열지 않기')
                            &&text.includes('닫기')){scope=current;break;}
                        }
                      }
                      scope=scope||currentDocument.body;
                      const close=[...scope.querySelectorAll('button,a,[role="button"],span,div')]
                        .filter(element=>visible(element)&&normalize(element.innerText||element.textContent)==='닫기')
                        .sort((left,right)=>left.children.length-right.children.length)[0];
                      if(!close)return false;
                      (close.closest('button,a,[role="button"]')||close).click();
                      return true;
                    }
                    for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                      try{if(frame.contentDocument&&visit(frame.contentDocument))return true;}catch{}
                    }
                    return false;
                  };
                  return visit(document);
                })()
                """;
            if (!await session.EvaluateBooleanAsync(
                    closeNoticeExpression,
                    userGesture: true,
                    cancellationToken))
            {
                AppLogger.Info(
                    "Workflow",
                    "업무포털 공지창의 닫기 버튼을 찾지 못해 자동 닫기를 건너뜁니다.");
                continue;
            }

            await Task.Delay(300, cancellationToken);
            var noticeStillVisible = await session.EvaluateBooleanAsync(
                noticeVisibleExpression,
                cancellationToken: cancellationToken);
            if (noticeStillVisible)
            {
                AppLogger.Info(
                    "Workflow",
                    "업무포털 공지창이 바로 닫히지 않아 기다리지 않고 다음 단계로 진행합니다.");
            }
            else
            {
                AppLogger.Info("Workflow", weekSelected
                    ? "업무포털 공지창을 1주일 동안 표시하지 않도록 닫았습니다."
                    : "업무포털 공지창을 닫았습니다.");
            }
        }
    }

    private async Task<DevToolsTarget?> WaitForApplicationTargetAsync(
        string domain,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(300, cancellationToken);
            var targets = await DevToolsDiscovery.GetTargetsAsync(_devToolsPort, cancellationToken);
            var target = FindPageTarget(targets, domain);
            if (target is not null)
            {
                return target;
            }
        }

        return null;
    }

    private static DevToolsTarget? FindPageTarget(IEnumerable<DevToolsTarget> targets, string domain)
    {
        return targets.FirstOrDefault(target =>
            target.Type == "page"
            && target.Url.Contains(domain, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task WaitForNiceReadyAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        await EnsureNiceSessionAvailableAsync(session, cancellationToken);
        const string expression = "(()=>{if(document.readyState!=='complete')return false;"
            + "const docs=[];const add=d=>{if(!d||docs.includes(d))return;docs.push(d);"
            + "for(const f of d.querySelectorAll('iframe,frame')){try{add(f.contentDocument)}catch{}}};add(document);"
            + "return docs.some(d=>[...d.querySelectorAll('.cl-text')].some(e=>{const t=(e.textContent||'').trim();"
            + "return t==='복무'||t.startsWith('복무 ');})||!!d.querySelector('[title=\"기본메뉴 및 승인사항\"],.btn-asd.mymenu'));})()";
        await WaitForConditionAsync(
            session,
            expression,
            TimeSpan.FromSeconds(45),
            cancellationToken,
            "나이스 기본 메뉴를 준비하는 시간이 초과되었습니다.");
        await EnsureNiceSessionAvailableAsync(session, cancellationToken);
    }

    private static async Task EnsureNiceSessionAvailableAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        if (await session.EvaluateBooleanAsync(
                NiceLoggedOutExpression(),
                cancellationToken: cancellationToken))
        {
            throw new PortalSessionExpiredException(
                "나이스",
                "나이스가 로그아웃되었습니다. 브라우저에서 나이스에 다시 로그인한 뒤 연결해 주세요.");
        }

        if (!await TryCloseVisibleNiceSecurityShutdownDialogAsync(session, cancellationToken))
        {
            return;
        }

        throw new PortalSessionExpiredException(
            "나이스",
            "나이스 세션이 정보보호 정책에 따라 종료되었습니다. 브라우저에서 나이스에 다시 로그인한 뒤 연결해 주세요.");
    }

    private static async Task<bool> TryCloseVisibleNiceSecurityShutdownDialogAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        var noticeVisibleExpression = NiceSecurityShutdownVisibleExpression();
        if (!await session.EvaluateBooleanAsync(
                noticeVisibleExpression,
                cancellationToken: cancellationToken))
        {
            return false;
        }

        AppLogger.Info("Workflow", "나이스 보안 종료 안내창을 확인했습니다.");
        await session.ActivateTargetAsync(cancellationToken);
        const string confirmElementExpression = """
            (()=>{
              const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
              const compact=value=>normalize(value).replace(/\s/g,'');
              const visible=element=>{
                if(!element)return false;
                const rect=element.getBoundingClientRect();
                const view=element.ownerDocument?.defaultView;
                const style=view?.getComputedStyle(element);
                return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                  &&style?.display!=='none'&&style?.visibility!=='hidden'
                  &&!element.disabled&&element.getAttribute?.('aria-disabled')!=='true';
              };
              const isShutdown=element=>{
                const text=compact(element?.innerText||element?.textContent||'');
                return text.includes('정보보호를위해시스템을종료')
                  ||text.includes('세션DB정보가없어시스템을종료')
                  ||text.includes('세션이종료되었습니다')
                  ||text.includes('다시로그인하신후서비스를이용해주시기바랍니다');
              };
              const elementText=element=>normalize(
                element.innerText||element.textContent||element.value
                ||element.getAttribute?.('aria-label')||element.title||'');
              const documents=[];
              const visit=currentDocument=>{
                if(!currentDocument||documents.includes(currentDocument))return;
                documents.push(currentDocument);
                for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                  try{visit(frame.contentDocument);}catch{}
                }
              };
              const popupSelector='[role="dialog"],.cl-dialog,.modal,[class*="popup"],[class*="layer"]';
              const getScopes=currentDocument=>{
                const scopes=[];
                const add=scope=>{
                  if(scope&&!scopes.includes(scope))scopes.push(scope);
                };
                for(const scope of currentDocument.querySelectorAll(popupSelector)){
                  if(visible(scope)&&isShutdown(scope))add(scope);
                }
                const message=[...currentDocument.querySelectorAll('h1,h2,h3,h4,.cl-text,span,div,p')]
                  .find(element=>visible(element)&&isShutdown(element));
                if(message){
                  add(message.closest(popupSelector));
                  if(!message.closest(popupSelector)){
                    for(let current=message.parentElement;current;current=current.parentElement){
                      if(visible(current)&&isShutdown(current)
                        &&elementText(current).includes('확인')){add(current);break;}
                    }
                  }
                }
                return scopes;
              };
              visit(document);
              for(const currentDocument of documents){
                for(const scope of getScopes(currentDocument)){
                  const actions=[...scope.querySelectorAll(
                    'button,a,[role="button"],input[type="button"],input[type="submit"],.cl-button')]
                    .filter(visible);
                  const confirm=actions.find(action=>elementText(action)==='확인');
                  if(confirm)return confirm;
                }
              }
              return null;
            })()
            """;

        var syntheticClickExpression = "(()=>{const element=(" + confirmElementExpression
            + ");if(!element)return false;element.click();return true;})()";
        if (await session.EvaluateBooleanAsync(
                syntheticClickExpression,
                userGesture: true,
                cancellationToken))
        {
            try
            {
                await WaitForConditionAsync(
                    session,
                    $"!({noticeVisibleExpression})",
                    TimeSpan.FromSeconds(2),
                    cancellationToken,
                    "나이스 보안 종료 안내창이 닫히는 시간이 초과되었습니다.");
                AppLogger.Info("Workflow", "나이스 보안 종료 안내창을 닫았습니다.");
                return true;
            }
            catch (TimeoutException)
            {
                AppLogger.Info("Workflow", "나이스 보안 종료 안내창을 실제 마우스 입력으로 다시 닫습니다.");
            }
        }

        const string focusConfirmExpression = "(()=>{const element=(" + confirmElementExpression
            + ");if(!element)return false;element.focus?.();return true;})()";
        if (await session.EvaluateBooleanAsync(
                focusConfirmExpression,
                userGesture: true,
                cancellationToken))
        {
            try
            {
                await session.PressKeyAsync("Enter", "Enter", 13, cancellationToken);
                await WaitForConditionAsync(
                    session,
                    $"!({noticeVisibleExpression})",
                    TimeSpan.FromSeconds(2),
                    cancellationToken,
                    "나이스 세션 종료 안내창이 닫히는 시간이 초과되었습니다.");
                AppLogger.Info("Workflow", "나이스 세션 종료 안내창을 키보드 입력으로 닫았습니다.");
                return true;
            }
            catch (TimeoutException)
            {
                AppLogger.Info("Workflow", "나이스 세션 종료 안내창의 키보드 입력을 다시 시도합니다.");
            }
        }

        try
        {
            await ClickElementCenterAsync(
                session,
                confirmElementExpression,
                "나이스 세션 종료 안내창의 확인 버튼을 찾지 못했습니다.",
                TimeSpan.FromSeconds(5),
                cancellationToken);
            await WaitForConditionAsync(
                session,
                $"!({noticeVisibleExpression})",
                TimeSpan.FromSeconds(10),
                cancellationToken,
                "나이스 세션 종료 안내창이 닫히는 시간이 초과되었습니다.");
            AppLogger.Info("Workflow", "나이스 세션 종료 안내창을 닫았습니다.");
        }
        catch (TimeoutException exception)
        {
            AppLogger.Info("Workflow", $"나이스 세션 종료 안내창 닫힘을 확인하지 못했습니다: {exception.Message}");
        }
        catch (InvalidOperationException exception)
        {
            AppLogger.Info("Workflow", $"나이스 세션 종료 안내창 확인 버튼 입력에 실패했습니다: {exception.Message}");
        }

        // 세션 종료 안내창을 확인한 이상, 닫힘 확인이 실패해도 일반 연결 실패로 처리하지 않습니다.
        // 그래야 대기 중인 업무 요청을 보존하고 사용자가 재로그인할 수 있습니다.
        return true;
    }

    private static string NiceSecurityShutdownVisibleExpression()
    {
        return """
            (()=>{
              const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
              const compact=value=>normalize(value).replace(/\s/g,'');
              const visible=element=>{
                if(!element)return false;
                const rect=element.getBoundingClientRect();
                const view=element.ownerDocument?.defaultView;
                const style=view?.getComputedStyle(element);
                return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                  &&style?.display!=='none'&&style?.visibility!=='hidden';
              };
              const isShutdown=element=>{
                const text=compact(element?.innerText||element?.textContent||'');
                return text.includes('정보보호를위해시스템을종료')
                  ||text.includes('세션DB정보가없어시스템을종료')
                  ||text.includes('세션이종료되었습니다')
                  ||text.includes('다시로그인하신후서비스를이용해주시기바랍니다');
              };
              const documents=[];
              const visit=currentDocument=>{
                if(!currentDocument||documents.includes(currentDocument))return;
                documents.push(currentDocument);
                for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                  try{visit(frame.contentDocument);}catch{}
                }
              };
              const popupSelector='[role="dialog"],.cl-dialog,.modal,[class*="popup"],[class*="layer"]';
              visit(document);
              return documents.some(currentDocument=>{
                if([...currentDocument.querySelectorAll(popupSelector)]
                  .some(scope=>visible(scope)&&isShutdown(scope)))return true;
                return [...currentDocument.querySelectorAll('h1,h2,h3,h4,.cl-text,span,div,p')]
                  .some(element=>visible(element)&&isShutdown(element));
              });
            })()
            """;
    }

    private static Task WaitForEdufineReadyAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        const string expression = "(()=>{if(document.readyState!=='complete')return false;"
            + "const docs=[];const add=d=>{if(!d||docs.includes(d))return;docs.push(d);"
            + "for(const f of d.querySelectorAll('iframe,frame')){try{add(f.contentDocument)}catch{}}};add(document);"
            + "return docs.some(d=>!!d.querySelector(\"[id$='cboJobList.comboedit:input']\")"
            + "||/(업무관리|학교회계)/.test(d.body?.innerText||''));})()";
        return WaitForConditionAsync(
            session,
            expression,
            TimeSpan.FromSeconds(45),
            cancellationToken,
            "K-에듀파인 업무 화면을 준비하는 시간이 초과되었습니다.");
    }

    private static async Task TryCloseVisibleEdufineNoticeAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        try
        {
            await CloseVisibleEdufineNoticeAsync(session, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            AppLogger.Info(
                "Workflow",
                $"K-에듀파인 공지사항 자동 닫기를 건너뛰고 다음 단계로 진행합니다: {exception.Message}");
        }
    }

    private static async Task CloseVisibleEdufineNoticeAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        const string noticeVisibleExpression = """
            (()=>{
              const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
              const visible=element=>{
                if(!element)return false;
                const rect=element.getBoundingClientRect();
                const view=element.ownerDocument?.defaultView;
                const style=view?.getComputedStyle(element);
                return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                  &&style?.display!=='none'&&style?.visibility!=='hidden';
              };
              const documents=[];
              const visit=currentDocument=>{
                if(!currentDocument||documents.includes(currentDocument))return;
                documents.push(currentDocument);
                for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                  try{visit(frame.contentDocument);}catch{}
                }
              };
              const popupSelector='[role="dialog"],.cl-dialog,.modal,[class*="popup"],[class*="layer"],[class*="notice"],[id*="popup"],[id*="notice"]';
              visit(document);
              return documents.some(currentDocument=>{
                const scopes=[...currentDocument.querySelectorAll(popupSelector)]
                  .filter(visible)
                  .some(scope=>normalize(scope.innerText||scope.textContent).includes('공지사항'));
                if(scopes)return true;
                return [...currentDocument.querySelectorAll('h1,h2,h3,h4,.cl-text,span,div')]
                  .some(element=>visible(element)&&normalize(element.textContent)==='공지사항'
                    &&!!element.closest(popupSelector));
              });
            })()
            """;

        if (!await session.EvaluateBooleanAsync(
                noticeVisibleExpression,
                cancellationToken: cancellationToken))
        {
            return;
        }

        AppLogger.Info("Workflow", "K-에듀파인 공지사항 안내창을 확인했습니다.");
        const string closeElementExpression = """
            (()=>{
              const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
              const visible=element=>{
                if(!element)return false;
                const rect=element.getBoundingClientRect();
                const view=element.ownerDocument?.defaultView;
                const style=view?.getComputedStyle(element);
                return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                  &&style?.display!=='none'&&style?.visibility!=='hidden'
                  &&!element.disabled&&element.getAttribute?.('aria-disabled')!=='true';
              };
              const documents=[];
              const visit=currentDocument=>{
                if(!currentDocument||documents.includes(currentDocument))return;
                documents.push(currentDocument);
                for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                  try{visit(frame.contentDocument);}catch{}
                }
              };
              const popupSelector='[role="dialog"],.cl-dialog,.modal,[class*="popup"],[class*="layer"],[class*="notice"],[id*="popup"],[id*="notice"]';
              const elementText=element=>normalize(
                element.innerText||element.textContent||element.value
                ||element.getAttribute?.('aria-label')||element.title||'');
              const isClose=element=>{
                const text=elementText(element);
                const label=normalize(element.getAttribute?.('aria-label')||element.title||'');
                const className=typeof element.className==='string'?element.className.toLowerCase():'';
                return text==='닫기'||/^(닫기|close|x)$/i.test(label)
                  ||/(^|[-_ ])(?:btn[-_ ]?)?close(?:$|[-_ ])/i.test(className)
                  ||className.includes('닫기');
              };
              const scopesFor=currentDocument=>{
                const scopes=[];
                const add=scope=>{
                  if(scope&&!scopes.includes(scope))scopes.push(scope);
                };
                for(const scope of currentDocument.querySelectorAll(popupSelector)){
                  if(visible(scope)&&elementText(scope).includes('공지사항'))add(scope);
                }
                for(const title of currentDocument.querySelectorAll('h1,h2,h3,h4,.cl-text,span,div')){
                  if(!visible(title)||normalize(title.textContent)!=='공지사항')continue;
                  add(title.closest(popupSelector));
                  if(!title.closest(popupSelector)){
                    for(let current=title.parentElement;current;current=current.parentElement){
                      if(visible(current)&&elementText(current).includes('공지사항')
                        &&elementText(current).includes('닫기')){add(current);break;}
                    }
                  }
                }
                return scopes;
              };
              visit(document);
              for(const currentDocument of documents){
                for(const scope of scopesFor(currentDocument)){
                  const actions=[...scope.querySelectorAll(
                    'button,a,[role="button"],input[type="button"],input[type="submit"],[aria-label],[title],[class*="close"],[class*="Close"]')]
                    .filter(visible)
                    .filter(isClose)
                    .sort((left,right)=>left.children.length-right.children.length);
                  if(actions.length>0)return actions[0];
                }
              }
              return null;
            })()
            """;

        var syntheticClickExpression = "(()=>{const element=(" + closeElementExpression
            + ");if(!element)return false;element.click();return true;})()";
        if (await session.EvaluateBooleanAsync(
                syntheticClickExpression,
                userGesture: true,
                cancellationToken))
        {
            try
            {
                await WaitForConditionAsync(
                    session,
                    $"!({noticeVisibleExpression})",
                    TimeSpan.FromSeconds(2),
                    cancellationToken,
                    "K-에듀파인 공지사항 안내창의 DOM 닫기를 재시도합니다.");
                AppLogger.Info("Workflow", "K-에듀파인 공지사항 안내창을 닫았습니다.");
                return;
            }
            catch (TimeoutException)
            {
                AppLogger.Info("Workflow", "K-에듀파인 공지사항 안내창을 실제 마우스 입력으로 다시 닫습니다.");
            }
        }

        await ClickElementCenterAsync(
            session,
            closeElementExpression,
            "K-에듀파인 공지사항 안내창의 닫기 버튼을 찾지 못했습니다.",
            TimeSpan.FromSeconds(5),
            cancellationToken);
        await WaitForConditionAsync(
            session,
            $"!({noticeVisibleExpression})",
            TimeSpan.FromSeconds(10),
            cancellationToken,
            "K-에듀파인 공지사항 안내창이 닫히는 시간이 초과되었습니다.");
        AppLogger.Info("Workflow", "K-에듀파인 공지사항 안내창을 닫았습니다.");
    }

    private static async Task TryCloseVisibleNiceNoticeDialogAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        try
        {
            await CloseVisibleNiceNoticeDialogAsync(session, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            AppLogger.Info(
                "Workflow",
                $"나이스 공지사항 자동 닫기를 건너뛰고 다음 단계로 진행합니다: {exception.Message}");
        }
    }

    private static async Task CloseVisibleNiceNoticeDialogAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        const string noticeVisibleExpression = """
            (()=>{
              const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
              const visible=element=>{
                if(!element)return false;
                const rect=element.getBoundingClientRect();
                const view=element.ownerDocument?.defaultView;
                const style=view?.getComputedStyle(element);
                return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                  &&style?.display!=='none'&&style?.visibility!=='hidden';
              };
              const documents=[];
              const visit=currentDocument=>{
                if(!currentDocument||documents.includes(currentDocument))return;
                documents.push(currentDocument);
                for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                  try{visit(frame.contentDocument);}catch{}
                }
              };
              visit(document);
              return documents.some(currentDocument=>{
                const dialogs=[...currentDocument.querySelectorAll('.cl-dialog,[role="dialog"],.modal,[class*="popup"]')];
                if(dialogs.some(dialog=>{
                  const text=normalize(dialog.innerText||dialog.textContent);
                  return visible(dialog)&&text.includes('공지사항')&&text.includes('전달사항내용조회');
                }))return true;
                const elements=[...currentDocument.querySelectorAll('.cl-text,h1,h2,h3,span,div')];
                const noticeTitle=elements.some(element=>visible(element)&&normalize(element.textContent)==='공지사항');
                const detailTitle=elements.some(element=>visible(element)&&normalize(element.textContent)==='전달사항내용조회');
                return noticeTitle&&detailTitle;
              });
            })()
            """;

        if (!await session.EvaluateBooleanAsync(
                noticeVisibleExpression,
                cancellationToken: cancellationToken))
        {
            return;
        }

        AppLogger.Info("Workflow", "나이스 공지사항 안내창을 확인했습니다.");
        const string closeElementExpression = """
            (()=>{
              const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
              const visible=element=>{
                if(!element)return false;
                const rect=element.getBoundingClientRect();
                const view=element.ownerDocument?.defaultView;
                const style=view?.getComputedStyle(element);
                return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                  &&style?.display!=='none'&&style?.visibility!=='hidden'
                  &&!element.disabled&&element.getAttribute?.('aria-disabled')!=='true';
              };
              const documents=[];
              const visit=currentDocument=>{
                if(!currentDocument||documents.includes(currentDocument))return;
                documents.push(currentDocument);
                for(const frame of currentDocument.querySelectorAll('iframe,frame')){
                  try{visit(frame.contentDocument);}catch{}
                }
              };
              visit(document);
              for(const currentDocument of documents){
                const dialogs=[...currentDocument.querySelectorAll('.cl-dialog,[role="dialog"],.modal,[class*="popup"]')];
                let scope=dialogs.find(dialog=>{
                  const text=normalize(dialog.innerText||dialog.textContent);
                  return visible(dialog)&&text.includes('공지사항')&&text.includes('전달사항내용조회');
                });
                if(!scope){
                  const elements=[...currentDocument.querySelectorAll('.cl-text,h1,h2,h3,span,div')];
                  const noticeTitle=elements.find(element=>visible(element)&&normalize(element.textContent)==='공지사항');
                  const detailTitle=elements.find(element=>visible(element)&&normalize(element.textContent)==='전달사항내용조회');
                  if(!noticeTitle||!detailTitle)continue;
                  scope=noticeTitle.closest('.cl-dialog,[role="dialog"],.modal,[class*="popup"]')||currentDocument.body;
                }
                const actions=[...scope.querySelectorAll('.cl-button,button,a,[role="button"],input[type="button"],input[type="submit"],.cl-dialog-close')]
                  .filter(visible);
                return actions.find(action=>normalize(action.innerText||action.textContent||action.value)==='닫기')
                  ||actions.find(action=>action.classList?.contains('cl-dialog-close'))
                  ||actions.find(action=>/^(닫기|close)$/i.test(normalize(action.getAttribute?.('aria-label')||action.title)))
                  ||null;
              }
              return null;
            })()
            """;

        var syntheticClickExpression = "(()=>{const element=(" + closeElementExpression
            + ");if(!element)return false;element.click();return true;})()";
        if (await session.EvaluateBooleanAsync(
                syntheticClickExpression,
                userGesture: true,
                cancellationToken))
        {
            try
            {
                await WaitForConditionAsync(
                    session,
                    $"!({noticeVisibleExpression})",
                    TimeSpan.FromSeconds(2),
                    cancellationToken,
                    "나이스 공지사항 안내창의 DOM 닫기를 재시도합니다.");
                AppLogger.Info("Workflow", "나이스 공지사항 안내창을 닫았습니다.");
                return;
            }
            catch (TimeoutException)
            {
                AppLogger.Info("Workflow", "나이스 공지사항 안내창을 실제 마우스 입력으로 다시 닫습니다.");
            }
        }

        await ClickElementCenterAsync(
            session,
            closeElementExpression,
            "나이스 공지사항 안내창의 닫기 버튼을 찾지 못했습니다.",
            TimeSpan.FromSeconds(5),
            cancellationToken);
        await WaitForConditionAsync(
            session,
            $"!({noticeVisibleExpression})",
            TimeSpan.FromSeconds(10),
            cancellationToken,
            "나이스 공지사항 안내창이 닫히는 시간이 초과되었습니다.");
        AppLogger.Info("Workflow", "나이스 공지사항 안내창을 닫았습니다.");
    }

    private static async Task EnsureNiceDutyMenuExpandedAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (await IsNiceMenuVisibleAsync(
                    session,
                    "개인근무상황관리",
                    cancellationToken))
            {
                return;
            }

            await EnsureNiceBaseMenuVisibleAsync(session, cancellationToken);
            await ClickNiceDutyMenuExpandIconAsync(session, cancellationToken);
            try
            {
                await WaitForConditionAsync(
                    session,
                    NiceMenuVisibleExpression("개인근무상황관리"),
                    TimeSpan.FromSeconds(12),
                    cancellationToken,
                    "나이스 복무 하위 메뉴를 여는 시간이 초과되었습니다.");
                return;
            }
            catch (TimeoutException exception) when (
                attempt < 3 && exception is not DevToolsCommandTimeoutException)
            {
                AppLogger.Info("Workflow", $"나이스 복무 메뉴 열기를 재시도합니다. ({attempt}/3)");
                await Task.Delay(750, cancellationToken);
            }
        }

        throw new TimeoutException("나이스 복무 하위 메뉴를 열지 못했습니다.");
    }

    private static async Task EnsureNiceBaseMenuVisibleAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        if (await IsNiceMenuVisibleAsync(session, "복무", cancellationToken))
        {
            return;
        }

        AppLogger.Info(
            "Workflow",
            "현재 작업 화면과 무관하게 나이스 기본메뉴에서 복무 메뉴를 준비합니다.");
        const string baseMenuButtonExpression =
            "(()=>[...document.querySelectorAll('.btn-asd.mymenu,[title=\"기본메뉴 및 승인사항\"]')]"
            + ".find(e=>{const r=e.getBoundingClientRect(),s=getComputedStyle(e);"
            + "return r.width>0&&r.height>0&&r.x>=0&&r.y>=0"
            + "&&s.display!=='none'&&s.visibility!=='hidden';})||null)()";
        await ClickElementCenterAsync(
            session,
            baseMenuButtonExpression,
            "나이스 기본메뉴 버튼을 찾지 못했습니다.",
            TimeSpan.FromSeconds(5),
            cancellationToken);
        await WaitForConditionAsync(
            session,
            NiceMenuVisibleExpression("복무"),
            TimeSpan.FromSeconds(15),
            cancellationToken,
            "나이스 기본메뉴에서 복무 메뉴를 불러오는 시간이 초과되었습니다.");
        // 기본메뉴 조회가 끝나며 사이드 메뉴 DOM이 한 번 더 그려질 수 있으므로
        // 재렌더링 직후의 사라질 요소를 클릭하지 않도록 잠시 안정화한다.
        await Task.Delay(750, cancellationToken);
    }

    private static async Task NavigateNiceMenuToControlAsync(
        DevToolsSession session,
        string menuName,
        string controlText,
        CancellationToken cancellationToken)
    {
        var attemptTimeouts = new[]
        {
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(20),
        };

        for (var attempt = 0; attempt < attemptTimeouts.Length; attempt++)
        {
            var pageReadyExpression =
                $"({NiceTaskTabSelectedExpression(menuName)})"
                + $"&&({NiceTaskControlVisibleExpression(menuName, controlText)})";
            var taskTabWasVisible = await session.EvaluateBooleanAsync(
                NiceTaskTabSelectedExpression(menuName),
                cancellationToken: cancellationToken);
            await EnsureNiceDutyMenuExpandedAsync(session, cancellationToken);
            await ClickNiceMenuAsync(session, menuName, cancellationToken);

            if (taskTabWasVisible)
            {
                await WaitForConditionAsync(
                    session,
                    $"({pageReadyExpression})"
                        + $"||!({NiceTaskTabSelectedExpression(menuName)})",
                    attemptTimeouts[attempt],
                    cancellationToken,
                    $"{menuName} 화면 전환 상태를 확인하는 시간이 초과되었습니다.");
                if (await session.EvaluateBooleanAsync(
                        pageReadyExpression,
                        cancellationToken: cancellationToken))
                {
                    return;
                }

                AppLogger.Info(
                    "Workflow",
                    $"{menuName} 탭 종료를 감지해 메뉴 이동을 즉시 다시 시도합니다.");
                continue;
            }

            try
            {
                await WaitForConditionAsync(
                    session,
                    pageReadyExpression,
                    attemptTimeouts[attempt],
                    cancellationToken,
                    $"{menuName} 화면의 {controlText} 버튼을 준비하는 시간이 초과되었습니다.");
                return;
            }
            catch (TimeoutException exception) when (
                attempt + 1 < attemptTimeouts.Length
                && exception is not DevToolsCommandTimeoutException)
            {
                AppLogger.Info(
                    "Workflow",
                    $"{menuName} 탭 종료와 화면 이동이 겹쳐 메뉴 이동을 다시 시도합니다.");
            }
        }
    }

    private static async Task ResetStaleNiceTaskStateAsync(
        DevToolsSession session,
        string menuName,
        string controlText,
        bool forceReset,
        CancellationToken cancellationToken)
    {
        if (!forceReset)
        {
            var selectedTaskTabVisible = await session.EvaluateBooleanAsync(
                NiceSelectedTaskTabVisibleExpression(),
                cancellationToken: cancellationToken);
            if (selectedTaskTabVisible)
            {
                return;
            }

            var taskTabVisible = await session.EvaluateBooleanAsync(
                NiceTaskTabSelectedExpression(menuName),
                cancellationToken: cancellationToken);
            var controlVisible = await session.EvaluateBooleanAsync(
                NiceControlVisibleExpression(controlText),
                cancellationToken: cancellationToken);
            if (taskTabVisible || !controlVisible)
            {
                return;
            }
        }

        AppLogger.Info(
            "Workflow",
            $"{menuName} 탭 없이 남은 이전 화면을 정리합니다.");
        if (!await IsNiceMenuVisibleAsync(session, menuName, cancellationToken))
        {
            return;
        }

        await ClickNiceDutyMenuExpandIconAsync(session, cancellationToken);
        await WaitForConditionAsync(
            session,
            $"!({NiceMenuVisibleExpression(menuName)})",
            TimeSpan.FromSeconds(3),
            cancellationToken,
            $"{menuName}의 이전 메뉴 상태를 정리하는 시간이 초과되었습니다.");
    }

    private static async Task ClickNiceDutyMenuExpandIconAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        var dutyMenuText = JsonSerializer.Serialize("복무");
        var expandIconExpression = "(()=>{const n=" + dutyMenuText + ";"
            + "const norm=v=>(v||'').replace(/\\s+/g,' ').trim();"
            + "const visible=e=>{if(!e)return false;const r=e.getBoundingClientRect(),s=getComputedStyle(e);"
            + "return r.width>0&&r.height>0&&r.x>=0&&s.display!=='none'&&s.visibility!=='hidden';};"
            + "const links=[...document.querySelectorAll('a.cl-sidenavigation-item,a[title]')].filter(visible);"
            + "const item=links.find(e=>norm(e.getAttribute('title'))===n)"
            + "||links.find(e=>[...e.querySelectorAll('.cl-text')].some(t=>norm(t.textContent)===n&&visible(t)))"
            + "||[...document.querySelectorAll('.cl-text')].find(t=>norm(t.textContent)===n&&visible(t))"
            + "?.closest('a.cl-sidenavigation-item,a');"
            + "return item?.querySelector('.cl-expand-icon,[class*=\"expand\"]')||item||null;})()";
        try
        {
            await ClickElementCenterAsync(
                session,
                expandIconExpression,
                "나이스 복무 메뉴의 펼침 버튼을 찾지 못했습니다.",
                TimeSpan.FromSeconds(3),
                cancellationToken);
        }
        catch (InvalidOperationException)
        {
            var visibleMenus = await session.EvaluateStringAsync(
                "(()=>{const visible=e=>{const r=e.getBoundingClientRect(),s=getComputedStyle(e);"
                    + "return r.width>0&&r.height>0&&r.x>=0&&s.display!=='none'&&s.visibility!=='hidden';};"
                    + "return JSON.stringify([...document.querySelectorAll('a.cl-sidenavigation-item,.cl-text')]"
                    + ".filter(visible).map(e=>((e.getAttribute?.('title')||e.textContent||'')+'')"
                    + ".replace(/\\s+/g,' ').trim()).filter(Boolean).slice(0,30));})()",
                cancellationToken);
            AppLogger.Info("Workflow", $"나이스 복무 메뉴 탐색 실패 화면 항목: {visibleMenus}");
            throw;
        }
    }

    private static async Task ClickNiceMenuAsync(
        DevToolsSession session,
        string menuName,
        CancellationToken cancellationToken)
    {
        var value = JsonSerializer.Serialize(menuName);
        var elementExpression = "(()=>{const n=" + value + ";"
            + "const norm=v=>(v||'').replace(/\\s+/g,' ').trim();"
            + "const visible=e=>{if(!e)return false;const r=e.getBoundingClientRect(),s=getComputedStyle(e);"
            + "return r.width>0&&r.height>0&&r.x>=0&&s.display!=='none'&&s.visibility!=='hidden';};"
            + "const t=[...document.querySelectorAll('.cl-text')].find(e=>norm(e.textContent)===n&&visible(e));"
            + "if(t)return t.closest('a')||t;"
            + "return [...document.querySelectorAll('a.cl-sidenavigation-item,a[title]')]"
            + ".find(e=>visible(e)&&(norm(e.getAttribute('title'))===n||norm(e.textContent)===n))||null;})()";
        await ClickElementCenterAsync(
            session,
            elementExpression,
            $"나이스에서 {menuName} 메뉴를 찾지 못했습니다.",
            TimeSpan.FromSeconds(15),
            cancellationToken);
    }

    private static Task<bool> IsNiceMenuVisibleAsync(
        DevToolsSession session,
        string menuName,
        CancellationToken cancellationToken)
    {
        return session.EvaluateBooleanAsync(NiceMenuVisibleExpression(menuName), cancellationToken: cancellationToken);
    }

    private static async Task<string> GetVisibleNiceRequestDialogAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        const string expression = "(()=>{const names=['근무상황신청','출장신청'];const visible=e=>{"
            + "const r=e.getBoundingClientRect(),s=getComputedStyle(e);return r.width>0&&r.height>0&&r.x>=0&&r.y>=0"
            + "&&s.display!=='none'&&s.visibility!=='hidden';};for(const e of document.querySelectorAll('.cl-dialog-header .cl-text,h1.cl-text')){"
            + "const t=(e.textContent||'').trim();if(names.includes(t)&&visible(e))return t;}return '';})()";
        return await session.EvaluateStringAsync(expression, cancellationToken) ?? string.Empty;
    }

    private static async Task CloseVisibleNiceRequestDialogAsync(
        DevToolsSession session,
        string dialogTitle,
        CancellationToken cancellationToken)
    {
        var title = JsonSerializer.Serialize(dialogTitle);
        var elementExpression = "(()=>{const n=" + title + ";const visible=e=>{const r=e.getBoundingClientRect(),s=getComputedStyle(e);"
            + "return r.width>0&&r.height>0&&r.x>=0&&r.y>=0&&s.display!=='none'&&s.visibility!=='hidden';};"
            + "const h=[...document.querySelectorAll('.cl-dialog-header .cl-text,h1.cl-text')].find(e=>"
            + "(e.textContent||'').trim()===n&&visible(e));if(!h)return null;const d=h.closest('.cl-dialog');if(!d)return null;"
            + "return d.querySelector('.cl-dialog-header .cl-dialog-close')||d.querySelector('.cl-dialog-close')"
            + "||[...d.querySelectorAll('.cl-button')].find(e=>(e.textContent||'').trim()==='닫기'&&visible(e));"
            + "})()";
        var dialogClosedExpression =
            $"!(()=>{{const n={title};const visible=e=>{{const r=e.getBoundingClientRect(),s=getComputedStyle(e);"
            + "return r.width>0&&r.height>0&&s.display!=='none'&&s.visibility!=='hidden';};"
            + "return [...document.querySelectorAll('.cl-dialog-header .cl-text,h1.cl-text')]"
            + ".some(e=>(e.textContent||'').trim()===n&&visible(e));})()";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await ClickElementCenterAsync(
                session,
                elementExpression,
                $"열려 있는 {dialogTitle} 입력창의 닫기 버튼을 찾지 못했습니다.",
                TimeSpan.FromSeconds(5),
                cancellationToken);
            try
            {
                await WaitForConditionAsync(
                    session,
                    dialogClosedExpression,
                    attempt == 0 ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(8),
                    cancellationToken,
                    $"{dialogTitle} 입력창이 닫히는 시간이 초과되었습니다.");
                break;
            }
            catch (TimeoutException exception) when (
                attempt == 0 && exception is not DevToolsCommandTimeoutException)
            {
                AppLogger.Info("Workflow", $"{dialogTitle} 입력창 닫기를 다시 시도합니다.");
            }
        }
        AppLogger.Info("Workflow", $"{dialogTitle} 입력창을 닫았습니다.");
    }

    private static async Task SelectEdufineJobAsync(
        DevToolsSession session,
        string jobName,
        CancellationToken cancellationToken)
    {
        const string inputSelector = "[id$='cboJobList.comboedit:input']";
        await WaitForConditionAsync(
            session,
            $"!!document.querySelector({JsonSerializer.Serialize(inputSelector)})",
            TimeSpan.FromSeconds(20),
            cancellationToken);

        var jobNames = await ReadEdufineJobNamesAsync(session, cancellationToken);
        var jobIndex = jobNames.FindIndex(name => string.Equals(name, jobName, StringComparison.Ordinal));
        if (jobIndex < 0)
        {
            throw new InvalidOperationException(
                $"K-에듀파인 업무 목록에서 {jobName}을(를) 찾지 못했습니다. "
                + $"감지된 업무: {string.Join(", ", jobNames)}");
        }

        AppLogger.Info(
            "Workflow",
            $"K-에듀파인 업무 목록: {string.Join(", ", jobNames)} / {jobName} 위치: {jobIndex + 1}번째");

        var current = await session.EvaluateStringAsync(
            $"document.querySelector({JsonSerializer.Serialize(inputSelector)})?.value ?? ''",
            cancellationToken);
        if (string.Equals(current, jobName, StringComparison.Ordinal))
        {
            return;
        }

        var serializedJobName = JsonSerializer.Serialize(jobName);
        var selectExpression = "(()=>{const wanted=" + serializedJobName + ";"
            + "const application=globalThis.nexacro?.getApplication?.()||globalThis.application;"
            + "const combo=application?.mainframe?.MainVFrameSet?.TopFrame?.form?.cboJobList;"
            + "const dataset=combo?.getInnerDataset?.()||combo?._innerdataset;"
            + "if(!combo||!dataset||typeof combo._on_value_change!=='function')return false;"
            + "const dataColumn=combo.datacolumn||'menuNm',codeColumn=combo.codecolumn||'menuId';"
            + "let targetIndex=-1;for(let row=0;row<dataset.getRowCount();row++){"
            + "const name=((dataset.getColumn(row,dataColumn)||'')+'').replace(/\\s+/g,' ').trim();"
            + "if(name===wanted){targetIndex=row;break;}}if(targetIndex<0)return false;"
            + "const postText=((dataset.getColumn(targetIndex,dataColumn)||'')+'').replace(/\\s+/g,' ').trim();"
            + "const postValue=dataset.getColumn(targetIndex,codeColumn);"
            + "const changed=combo._on_value_change(combo.index,combo.text,combo.value,targetIndex,postText,postValue);"
            + "combo.redraw?.();return changed!==false;})()";
        var selectionDispatched = await session.EvaluateBooleanAsync(
            selectExpression,
            userGesture: true,
            cancellationToken);
        if (!selectionDispatched)
        {
            throw new InvalidOperationException($"K-에듀파인에서 {jobName} 선택 이벤트를 실행하지 못했습니다.");
        }

        await WaitForConditionAsync(
            session,
            $"document.querySelector({JsonSerializer.Serialize(inputSelector)})?.value === {JsonSerializer.Serialize(jobName)}",
            TimeSpan.FromSeconds(25),
            cancellationToken);
        AppLogger.Info("Workflow", $"K-에듀파인 업무 선택 결과: {jobName}");
        await Task.Delay(800, cancellationToken);
    }

    private static async Task<List<string>> ReadEdufineJobNamesAsync(
        DevToolsSession session,
        CancellationToken cancellationToken)
    {
        const string expression = """
            (()=>{
              const application=globalThis.nexacro?.getApplication?.()||globalThis.application;
              const combo=application?.mainframe?.MainVFrameSet?.TopFrame?.form?.cboJobList;
              const dataset=combo?.getInnerDataset?.()||combo?._innerdataset;
              if(!combo||!dataset||typeof dataset.getRowCount!=='function')return '[]';
              const dataColumn=combo.datacolumn||'menuNm';
              const names=[];
              for(let row=0;row<dataset.getRowCount();row++){
                const name=((dataset.getColumn(row,dataColumn)||'')+'').replace(/\s+/g,' ').trim();
                if(name)names.push(name);
              }
              return JSON.stringify(names);
            })()
            """;
        var json = await session.EvaluateStringAsync(expression, cancellationToken);
        var jobNames = string.IsNullOrWhiteSpace(json)
            ? new List<string>()
            : JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        if (jobNames.Count == 0)
        {
            throw new InvalidOperationException("K-에듀파인 업무 목록을 읽지 못했습니다.");
        }

        return jobNames;
    }

    private static async Task ClickEdufineTopMenuAsync(
        DevToolsSession session,
        string menuName,
        CancellationToken cancellationToken)
    {
        var name = JsonSerializer.Serialize(menuName);
        var elementExpression = "(()=>{const n=" + name + ";const v=e=>{const r=e.getBoundingClientRect();return r.width>0&&r.height>0&&r.x>=0};"
            + "const xs=[...document.querySelectorAll('[id*=\"TopFrame\"][id*=\"btnMenu_\"]')].filter(e=>(e.textContent||'').trim()===n&&v(e));"
            + "return xs.find(x=>x.id.endsWith(':icontext'))||xs[0]||null;})()";
        await ClickElementCenterAsync(
            session,
            elementExpression,
            $"K-에듀파인 상단에서 {menuName} 메뉴를 찾지 못했습니다.",
            TimeSpan.FromSeconds(15),
            cancellationToken);

        await Task.Delay(800, cancellationToken);
    }

    private static async Task ClickEdufineMegaMenuAsync(
        DevToolsSession session,
        string menuName,
        CancellationToken cancellationToken)
    {
        var name = JsonSerializer.Serialize(menuName);
        var elementExpression = "(()=>{const n=" + name + ";const v=e=>{const r=e.getBoundingClientRect();return r.width>0&&r.height>0&&r.x>=0};"
            + "const xs=[...document.querySelectorAll('[id*=\"pdvMegaMenu\"]')].filter(e=>(e.textContent||'').trim()===n&&v(e));"
            + "return xs.find(x=>x.id.endsWith(':text'))||xs.at(-1)||null;})()";
        await ClickElementCenterAsync(
            session,
            elementExpression,
            $"K-에듀파인에서 {menuName} 메뉴를 찾지 못했습니다.",
            TimeSpan.FromSeconds(20),
            cancellationToken);
    }

    private static async Task ClickElementCenterAsync(
        DevToolsSession session,
        string elementExpression,
        string errorMessage,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var rectExpression = "(()=>{const e=(" + elementExpression + ");if(!e)return null;"
            + "const r=e.getBoundingClientRect();let x=r.x,y=r.y;let view=e.ownerDocument?.defaultView;"
            + "while(view&&view!==window){const frame=view.frameElement;if(!frame)break;const fr=frame.getBoundingClientRect();"
            + "x+=fr.x;y+=fr.y;view=frame.ownerDocument?.defaultView;}return {x,y,w:r.width,h:r.height};})()";
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastException = null;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var rect = await session.EvaluateAsync(rectExpression, cancellationToken: cancellationToken);
                if (rect.ValueKind == JsonValueKind.Object)
                {
                    var x = rect.GetProperty("x").GetDouble() + rect.GetProperty("w").GetDouble() / 2;
                    var y = rect.GetProperty("y").GetDouble() + rect.GetProperty("h").GetDouble() / 2;
                    await session.ClickAsync(x, y, cancellationToken);
                    return;
                }
            }
            catch (InvalidOperationException exception)
            {
                lastException = exception;
                AppLogger.Info("Workflow", "화면 요소가 다시 그려져 탐색을 재시도합니다.");
            }

            await Task.Delay(200, cancellationToken);
        }

        throw new InvalidOperationException(errorMessage, lastException);
    }

    private static async Task<IntPtr> WaitForEditorWindowAsync(
        HashSet<IntPtr> existingWindows,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        BrowserWindowItem? fallback = null;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var windows = BrowserWindowFinder
                .FindVisibleWindowsByProcess("WXSClient")
                .Where(window => window.Title.Contains("표준서식", StringComparison.Ordinal))
                .ToList();
            var newWindow = windows.FirstOrDefault(window => !existingWindows.Contains(window.Handle));
            if (newWindow is not null)
            {
                return newWindow.Handle;
            }

            fallback ??= windows.FirstOrDefault();
            await Task.Delay(300, cancellationToken);
        }

        if (fallback is not null)
        {
            return fallback.Handle;
        }

        throw new TimeoutException("기안 편집기 창이 열리지 않았습니다. WXSClient 설치 상태를 확인해 주세요.");
    }

    private static async Task ClickNiceControlAsync(
        DevToolsSession session,
        string menuName,
        string text,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        await ClickElementCenterAsync(
            session,
            NiceTaskControlElementExpression(menuName, text),
            errorMessage,
            TimeSpan.FromSeconds(20),
            cancellationToken);
    }

    private static async Task OpenNiceRequestDialogAsync(
        DevToolsSession session,
        string menuName,
        string dialogTitle,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var attemptTimeouts = new[]
        {
            TimeSpan.FromSeconds(3),
            TimeSpan.FromSeconds(8),
        };

        for (var attempt = 0; attempt < attemptTimeouts.Length; attempt++)
        {
            await ClickNiceControlAsync(
                session,
                menuName,
                "신청",
                errorMessage,
                cancellationToken);
            try
            {
                await WaitForVisibleTextAsync(
                    session,
                    dialogTitle,
                    attemptTimeouts[attempt],
                    cancellationToken);
                return;
            }
            catch (TimeoutException exception) when (
                attempt + 1 < attemptTimeouts.Length
                && exception is not DevToolsCommandTimeoutException)
            {
                AppLogger.Info(
                    "Workflow",
                    $"{dialogTitle} 입력창이 열리지 않아 신청 동작을 다시 시도합니다.");
                await NavigateNiceMenuToControlAsync(
                    session,
                    menuName,
                    "신청",
                    cancellationToken);
            }
        }
    }

    private static Task WaitForVisibleTextAsync(
        DevToolsSession session,
        string text,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var value = JsonSerializer.Serialize(text);
        var expression = "(()=>{const n=" + value + ";return [...document.querySelectorAll('*')].some(e=>{"
            + "const r=e.getBoundingClientRect(),s=getComputedStyle(e);return r.width>0&&r.height>0&&r.x>=0&&r.y>=0"
            + "&&s.display!=='none'&&s.visibility!=='hidden'&&(e.textContent||'').trim()===n;});})()";
        return WaitForConditionAsync(session, expression, timeout, cancellationToken);
    }

    private static Task WaitForTextAsync(
        DevToolsSession session,
        string text,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        bool searchFrames = false)
    {
        var expression = searchFrames
            ? TextExistsInFramesExpression(text)
            : $"(document.body?.innerText ?? '').includes({JsonSerializer.Serialize(text)})";
        return WaitForConditionAsync(session, expression, timeout, cancellationToken);
    }

    private static Task WaitForAllTextsAsync(
        DevToolsSession session,
        IReadOnlyCollection<string> texts,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var conditions = texts.Select(text =>
            $"(document.body?.innerText ?? '').includes({JsonSerializer.Serialize(text)})");
        return WaitForConditionAsync(
            session,
            string.Join(" && ", conditions),
            timeout,
            cancellationToken);
    }

    private static async Task WaitForConditionAsync(
        DevToolsSession session,
        string expression,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        string timeoutMessage = "업무 화면을 불러오는 시간이 초과되었습니다.")
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastException = null;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await session.EvaluateBooleanAsync(expression, cancellationToken: cancellationToken))
                {
                    return;
                }
            }
            catch (InvalidOperationException exception)
            {
                lastException = exception;
                AppLogger.Info("Workflow", "페이지 상태 확인을 재시도합니다.");
            }

            await Task.Delay(250, cancellationToken);
        }

        throw new TimeoutException(timeoutMessage, lastException);
    }

    private static string ClickPortalApplicationScript(string keyword)
    {
        var value = JsonSerializer.Serialize(keyword);
        return $$"""
            (()=>{
              const keyword={{value}};
              const normalize=value=>(value||'').replace(/\s+/g,' ').trim();
              const visible=element=>{
                if(!element)return false;
                const rect=element.getBoundingClientRect();
                const view=element.ownerDocument?.defaultView;
                const style=view?.getComputedStyle(element);
                return rect.width>0&&rect.height>0&&rect.x>=0&&rect.y>=0
                  &&style?.display!=='none'&&style?.visibility!=='hidden'
                  &&!element.disabled&&element.getAttribute?.('aria-disabled')!=='true';
              };
              const elementText=element=>normalize(
                element.innerText||element.textContent||element.value
                ||element.getAttribute?.('aria-label')||element.title||element.alt||'');
              const actionableSelector='a,button,[role="button"],[onclick],input[type="button"],input[type="submit"],.menuBtn';
              const searchableSelector=actionableSelector+',[aria-label],[title],img[alt]';
              const documents=[];
              const visit=documentToVisit=>{
                if(!documentToVisit||documents.includes(documentToVisit))return;
                documents.push(documentToVisit);
                for(const frame of documentToVisit.querySelectorAll('iframe,frame')){
                  try{visit(frame.contentDocument);}catch{}
                }
              };
              visit(document);
              const candidates=[];
              for(const currentDocument of documents){
                for(const element of currentDocument.querySelectorAll(searchableSelector)){
                  if(!visible(element))continue;
                  const text=elementText(element);
                  if(!text||text.length>80||!text.includes(keyword))continue;
                  const action=element.matches(actionableSelector)?element:element.closest(actionableSelector);
                  if(!visible(action))continue;
                  const actionText=elementText(action);
                  const compact=actionText.replace(/[\s‐‑‒–—―-]/g,'');
                  const exact=compact===keyword||compact===`K${keyword}`;
                  const score=(exact?100:0)+(element===action?20:0)-actionText.length;
                  const previous=candidates.find(candidate=>candidate.action===action);
                  if(!previous)candidates.push({action,score});
                  else if(score>previous.score)previous.score=score;
                }
              }
              candidates.sort((left,right)=>right.score-left.score);
              const best=candidates[0]?.action;
              if(!best)return false;
              best.scrollIntoView?.({block:'center',inline:'center'});
              best.click();
              return true;
            })()
            """;
    }

    private static string NiceMenuVisibleExpression(string menuName)
    {
        var value = JsonSerializer.Serialize(menuName);
        return "(()=>{const n=" + value + ";"
            + "const norm=v=>(v||'').replace(/\\s+/g,' ').trim();"
            + "return [...document.querySelectorAll('.cl-text,a.cl-sidenavigation-item,a[title]')].some(e=>{"
            + "const r=e.getBoundingClientRect(),s=getComputedStyle(e);"
            + "const text=e.matches('a[title]')?e.getAttribute('title'):e.textContent;"
            + "return norm(text)===n&&r.width>0&&r.height>0&&r.x>=0"
            + "&&s.display!=='none'&&s.visibility!=='hidden';});})()";
    }

    private static string NiceControlVisibleExpression(string text)
    {
        var value = JsonSerializer.Serialize(text);
        return "(()=>{const n=" + value + ";return [...document.querySelectorAll('.cl-button,button,a')].some(e=>{"
            + "const r=e.getBoundingClientRect(),s=getComputedStyle(e);return (e.textContent||'').trim()===n"
            + "&&r.width>0&&r.height>0&&r.x>=0&&r.y>=0&&s.display!=='none'&&s.visibility!=='hidden';});})()";
    }

    private static string NiceTaskTabSelectedExpression(string tabName)
    {
        var value = JsonSerializer.Serialize(tabName);
        return "(()=>{const n=" + value + ";return [...document.querySelectorAll('.cl-tabfolder-item')].some(e=>{"
            + "const r=e.getBoundingClientRect(),s=getComputedStyle(e);return (e.innerText||e.textContent||'').trim()===n"
            + "&&e.classList.contains('cl-selected')&&r.width>0&&r.height>0&&r.x>=0&&r.y>=0"
            + "&&s.display!=='none'&&s.visibility!=='hidden';});})()";
    }

    private static string NiceSelectedTaskTabVisibleExpression()
    {
        return "(()=>{return [...document.querySelectorAll('.cl-tabfolder-item.cl-selected')].some(e=>{"
            + "const r=e.getBoundingClientRect(),s=getComputedStyle(e);return !e.classList.contains('unable-to-close')"
            + "&&r.width>0&&r.height>0&&r.x>=0&&r.y>=0"
            + "&&s.display!=='none'&&s.visibility!=='hidden';});})()";
    }

    private static string NiceTaskControlVisibleExpression(
        string tabName,
        string controlText)
    {
        return $"!!({NiceTaskControlElementExpression(tabName, controlText)})";
    }

    private static string NiceTaskControlElementExpression(
        string tabName,
        string controlText)
    {
        var tabValue = JsonSerializer.Serialize(tabName);
        var controlValue = JsonSerializer.Serialize(controlText);
        return "(()=>{const tabName=" + tabValue + ",controlText=" + controlValue + ";"
            + "const visible=e=>{if(!e)return false;const r=e.getBoundingClientRect(),s=getComputedStyle(e);"
            + "return r.width>0&&r.height>0&&r.x>=0&&r.y>=0&&s.display!=='none'&&s.visibility!=='hidden';};"
            + "const item=[...document.querySelectorAll('.cl-tabfolder-item')].find(e=>"
            + "(e.innerText||e.textContent||'').trim()===tabName&&e.classList.contains('cl-selected')&&visible(e));"
            + "const tab=item?.querySelector('[role=\"tab\"][aria-controls]');"
            + "const panel=tab?document.getElementById(tab.getAttribute('aria-controls')):null;if(!panel)return null;"
            + "const xs=[...panel.querySelectorAll('.cl-button,button,a')].filter(e=>"
            + "(e.textContent||'').trim()===controlText&&visible(e));"
            + "return xs.find(e=>e.classList.contains('btn-primary')&&e.classList.contains('cl-button'))"
            + "||xs.find(e=>e.classList.contains('cl-button'))||xs[0]||null;})()";
    }

    private static string TextExistsInFramesExpression(string text)
    {
        var value = JsonSerializer.Serialize(text);
        return "(()=>{const n=" + value + ";const visit=d=>{if((d.body?.innerText||'').includes(n))return true;"
            + "for(const f of d.querySelectorAll('iframe,frame')){try{if(f.contentDocument&&visit(f.contentDocument))return true;}catch{}}"
            + "return false;};return visit(document);})()";
    }

    private static string ClickExactTextInFramesScript(string text)
    {
        var value = JsonSerializer.Serialize(text);
        return "(()=>{const n=" + value + ";const visit=d=>{const xs=[...d.querySelectorAll('*')].filter(e=>(e.textContent||'').trim()===n);"
            + "const e=xs.sort((a,b)=>a.children.length-b.children.length)[0];if(e){(e.closest('a,button')||e).click();return true;}"
            + "for(const f of d.querySelectorAll('iframe,frame')){try{if(f.contentDocument&&visit(f.contentDocument))return true;}catch{}}"
            + "return false;};return visit(document);})()";
    }
}
