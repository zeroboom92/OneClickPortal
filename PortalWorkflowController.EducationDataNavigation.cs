using System.Text.Json;

namespace BrowserThumbnailPrototype;

internal sealed partial class PortalWorkflowController
{
    private string EducationDataUnavailablePageScript => $$"""
        (() => !location.href.startsWith({{JsonSerializer.Serialize(_educationOffice.EducationDataOrigin + "/")}})
            || globalThis[Symbol.for('OneClickPortal.EducationDataApprovalMonitor')]?.adopted === false)()
        """;

    public async Task<WorkflowResult> OpenEducationDataApprovalAsync(bool incoming, CancellationToken cancellationToken)
    {
        if (!_educationOffice.SupportsEducationDataNotifications)
            throw new InvalidOperationException("소속 교육청 업무포털에 연결한 뒤 교데통 알림을 열어 주세요.");

        var title = incoming ? "내부승인 처리" : "내부승인 요청";
        _reportProgress($"교데통 {title} 목록을 여는 중");
        var target = await FindEducationDataUserTabAsync(cancellationToken)
            ?? throw new InvalidOperationException($"열려 있는 {_educationOffice.Name} 교데통 탭이 없습니다. 업무포털에서 교데통을 연 뒤 알림을 다시 눌러 주세요.");

        await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, cancellationToken);
        if (await session.EvaluateBooleanAsync(EducationDataUnavailablePageScript, cancellationToken: cancellationToken))
            throw new InvalidOperationException("교데통 사용자 탭을 열고 다시 눌러 주세요.");
        await session.ResumeBackgroundPageAsync(cancellationToken);
        await PrepareBrowserForUserAsync(session, cancellationToken);
        var deadline = Environment.TickCount64 + 15_000;
        var clicked = false;
        while (true)
        {
            var result = await session.EvaluateAsync(EducationDataApprovalNavigationScript(_educationOffice, incoming, !clicked),
                userGesture: !clicked, cancellationToken: cancellationToken);
            switch (result.ValueKind == JsonValueKind.String ? result.GetString() : null)
            {
                case "selected":
                    await PrepareBrowserForUserAsync(session, cancellationToken);
                    return new WorkflowResult($"교데통 {title} 목록을 열었습니다.",
                        ForegroundWindow: session.PresentedWindowHandle, KeepActivatedBrowser: true);
                case "opened":
                    clicked = true;
                    break;
                case "loading":
                case "waiting":
                    break;
                case "busy":
                    throw new InvalidOperationException("교데통에 열린 대화상자를 확인한 뒤 다시 눌러 주세요.");
                case "monitor":
                    throw new InvalidOperationException("교데통 사용자 탭을 열고 다시 눌러 주세요.");
                case "login":
                    throw new InvalidOperationException($"{_educationOffice.Name} 교데통에 로그인한 뒤 다시 눌러 주세요.");
                default:
                    throw new InvalidOperationException($"교데통에서 {title} 메뉴를 확인하지 못했습니다.");
            }
            if (Environment.TickCount64 >= deadline)
                throw new TimeoutException($"교데통 {title} 목록을 확인하는 시간이 초과되었습니다. 로그인 상태를 확인해 주세요.");
            await Task.Delay(200, cancellationToken);
        }
    }

    private async Task<DevToolsTarget?> FindEducationDataUserTabAsync(CancellationToken token)
    {
        var targets = await DevToolsDiscovery.GetTargetsAsync(_devToolsPort, token);
        var candidates = new List<DevToolsTarget>();
        foreach (var target in targets.Where(IsEducationDataPage))
        {
            // Standalone simulations can share the signed-in browser with a different
            // app process. Its observation tab is identifiable before foreground activation.
            await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, token);
            if (!await session.EvaluateBooleanAsync(EducationDataUnavailablePageScript, cancellationToken: token))
                candidates.Add(target);
        }
        if (candidates.Count < 2) return candidates.FirstOrDefault();

        string? sharedScope = null;
        DevToolsTarget? selected = null;
        var bestRank = -1;
        foreach (var target in candidates)
        {
            await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, target.Id, token);
            var info = await session.EvaluateAsync(EducationDataTabInspectionScript(_educationOffice), cancellationToken: token);
            if (info.ValueKind != JsonValueKind.Object || !info.TryGetProperty("scope", out var scopeValue)
                || scopeValue.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(scopeValue.GetString())
                || sharedScope is not null && sharedScope != scopeValue.GetString())
                throw new InvalidOperationException("교데통 탭들의 로그인 계정과 기관을 하나로 확인할 수 없습니다. 사용할 탭 하나를 남기고 다시 눌러 주세요.");
            sharedScope = scopeValue.GetString();
            var rank = info.GetProperty("visible").GetBoolean()
                ? (info.GetProperty("focused").GetBoolean() ? 2 : 1)
                : 0;
            if (rank > bestRank)
            {
                selected = target;
                bestRank = rank;
            }
        }
        return selected;
    }

    internal static string EducationDataTabInspectionScript(EducationOffice office) => $$"""
        (async () => {
          const info = { scope: '', visible: document.visibilityState === 'visible', focused: document.hasFocus() };
          try {
            if (!location.href.startsWith({{JsonSerializer.Serialize(office.EducationDataOrigin + "/")}})
                || location.pathname !== '/taskPotlMain'
                || globalThis[Symbol.for('OneClickPortal.EducationDataApprovalMonitor')]?.adopted === false) return info;
            const platform = globalThis.cpr?.core?.Platform?.INSTANCE;
            const roots = Object.values(platform?.getAllRunningAppInstances?.() || {})
              .filter(app => !app.disposed && app.app?.id === 'in/main/in_cof_cofmn01_m01');
            if (roots.length !== 1) return info;
            const session = roots[0].lookup('dmSession');
            const user = String(session?.getValue('userId') || '').trim();
            const office = String(session?.getValue('ognzCd') || '').trim();
            if (!user || !office) return info;
            const bytes = new TextEncoder().encode(JSON.stringify([location.origin, user, office]));
            const digest = await crypto.subtle.digest('SHA-256', bytes);
            info.scope = Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join('');
          } catch { /* Unknown scopes cannot be used to choose between open accounts. */ }
          return info;
        })()
        """;

    internal static string EducationDataApprovalNavigationScript(EducationOffice office, bool incoming, bool open) => $$"""
        (() => {
          try {
            if (globalThis[Symbol.for('OneClickPortal.EducationDataApprovalMonitor')]?.adopted === false) return 'monitor';
            if (!location.href.startsWith({{JsonSerializer.Serialize(office.EducationDataOrigin + "/")}})
                || location.pathname !== '/taskPotlMain') return 'login';
            const incoming = {{(incoming ? "true" : "false")}};
            const open = {{(open ? "true" : "false")}};
            const visible = el => {
              const rect = el.getBoundingClientRect();
              return rect.width > 0 && rect.height > 0 && getComputedStyle(el).visibility === 'visible'
                && !el.closest('[hidden],[inert],[aria-hidden="true"]');
            };
            const text = el => (el.innerText || el.textContent || '').replace(/\s+/g, '');
            if (Array.from(document.querySelectorAll('[role="dialog"],.cl-dialog')).some(visible)) return 'busy';
            const platform = globalThis.cpr?.core?.Platform?.INSTANCE;
            const apps = Object.values(platform?.getAllRunningAppInstances?.() || {}).filter(app => !app.disposed);
            const roots = apps.filter(app => app.app?.id === 'in/main/in_cof_cofmn01_m01');
            if (!roots.length) return 'loading';
            if (roots.length !== 1) return 'unavailable';
            const account = roots[0].lookup('dmSession');
            if (!String(account?.getValue('userId') || '').trim()
                || !String(account?.getValue('ognzCd') || '').trim()) return 'login';
            const prefix = 'in/myw/myw/mb/in_myw_mywmb01_';
            const target = apps.filter(app => app.app?.id === prefix + (incoming ? 'm02' : 'm01'));
            const other = apps.filter(app => app.app?.id === prefix + (incoming ? 'm01' : 'm02'));
            const rendered = control => {
              if (!control?.uuid) return false;
              const elements = Array.from(document.querySelectorAll('[data-usr-uuid]'))
                .filter(el => el.getAttribute('data-usr-uuid') === String(control.uuid));
              return elements.length === 1 && visible(elements[0]);
            };
            const displayed = app => {
              const grid = app.lookup('grdMain'), query = app.lookup('btnSearch');
              return grid?.dataSet?.id === 'dsInerAprv' && query?.text === '조회' && rendered(grid) && rendered(query);
            };
            if (target.length > 1) return 'unavailable';
            if (target.length === 1 && displayed(target[0]))
              return other.some(displayed) ? 'unavailable' : 'selected';
            if (!open) return 'waiting';
            {{EducationDataApprovalReader.OpenInternalApprovalMenuScript}}
          } catch { return 'unavailable'; }
        })()
        """;
}
