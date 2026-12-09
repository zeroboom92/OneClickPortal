namespace BrowserThumbnailPrototype;

internal static class EducationDataPreviewNavigation
{
    public static async Task OpenAsync(bool incoming, CancellationToken cancellationToken)
    {
        var office = EducationOfficeCatalog.GetByCode("jbe");
        var discovery = await DevToolsDiscovery.InspectPortalPortsAsync(office, cancellationToken);
        if (discovery.Port is not int port)
        {
            var ambiguous = discovery.Probes.Any(probe => probe.Status == DevToolsProbeStatus.Ambiguous);
            throw new InvalidOperationException(ambiguous
                ? "전북 업무포털이 열린 원클릭 로그인 브라우저가 여러 개입니다. 시험할 브라우저 하나만 남긴 뒤 알림을 다시 눌러 주세요."
                : "원클릭의 로그인 버튼으로 전북 업무포털에 로그인하고 연결한 뒤 알림을 다시 눌러 주세요.");
        }

        var owner = await BrowserEndpointOwner.ResolveProcessIdAsync(port, PortalBrowser.Edge, cancellationToken)
            ?? await BrowserEndpointOwner.ResolveProcessIdAsync(port, PortalBrowser.Chrome, cancellationToken);
        if (owner is not uint pid || (!BrowserEndpointOwner.IsBrowserProcess(pid, PortalBrowser.Edge)
            && !BrowserEndpointOwner.IsBrowserProcess(pid, PortalBrowser.Chrome)))
            throw new InvalidOperationException("연결할 Edge 또는 Chrome을 확인하지 못했습니다. 원클릭의 전북 업무포털 연결을 확인해 주세요.");

        cancellationToken.ThrowIfCancellationRequested();
        foreach (var window in BrowserWindowFinder.FindVisibleBrowserWindows())
        {
            NativeMethods.GetWindowThreadProcessId(window.Handle, out var windowOwner);
            if (windowOwner == pid && BrowserForeground.GrantToBrowser(window.Handle, port, window.ProcessName))
                break;
        }
        var controller = new PortalWorkflowController(port, office, _ => { });
        var result = await controller.OpenEducationDataApprovalAsync(incoming, cancellationToken);
        await BrowserForeground.EnsureWindowForegroundAsync(result.ForegroundWindow, port, cancellationToken);
    }
}
