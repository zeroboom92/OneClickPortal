using System.Text.Json;

namespace BrowserThumbnailPrototype;

internal sealed record EducationDataApprovalReadResult(
    string? Scope, IReadOnlyList<string>? Requests, IReadOnlyList<EducationDataApprovalResult>? Results, string Status);

internal sealed class EducationDataApprovalReader
{
    private const int MaxRows = 1000;
    private readonly SemaphoreSlim gate = new(1, 1);
    private (int Port, string Origin, string Id)? ownedTab;
    private string? confirmedRequestsScope;
    private string? confirmedResultsScope;

    public async Task<EducationDataApprovalReadResult> ReadAsync(int port, EducationOffice office, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!office.SupportsEducationDataNotifications)
            {
                await CloseOwnedTabAsync().ConfigureAwait(false);
                return Unavailable("소속 교육청을 확인해 주세요.");
            }
            var origin = office.EducationDataOrigin;
            if (ownedTab is { } previous && (previous.Port != port || previous.Origin != origin))
                await CloseOwnedTabAsync().ConfigureAwait(false);
            var targets = await DevToolsDiscovery.GetTargetsAsync(port, token).ConfigureAwait(false);
            if (ownedTab is { } old)
            {
                var target = targets.FirstOrDefault(t => t.Id == old.Id);
                if (target is null) ForgetOwnedTab();
                else if (target.Url != "about:blank" && !IsServiceTarget(target, origin))
                {
                    // A different office's workspace now belongs to the user. Keep tracking
                    // login redirects so the next poll does not open another helper tab.
                    if (!EducationOfficeCatalog.All.Any(other => IsServiceTarget(target, other.EducationDataOrigin)))
                        return Unavailable($"{office.Name} 교데통 로그인 상태를 확인해 주세요.");
                    ForgetOwnedTab();
                }
            }
            if (!targets.Any(t => IsServiceTarget(t, origin) && !EducationDataMonitorTabs.Contains(port, t.Id)))
            {
                await CloseOwnedTabAsync().ConfigureAwait(false);
                return Unavailable($"{office.Name} 교데통 탭을 열어 주세요.");
            }
            if (ownedTab is null)
            {
                token.ThrowIfCancellationRequested();
                // Capture the ID even when the caller disconnects during creation.
                using var creation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var tab = await DevToolsSession.CreateTargetAsync(port, new Uri(origin + "/taskPotlMain"),
                    creation.Token, background: true).ConfigureAwait(false);
                ownedTab = (port, origin, tab);
                EducationDataMonitorTabs.Add(port, tab);
            }
            token.ThrowIfCancellationRequested();
            await using var session = await DevToolsSession.ConnectAsync(port, ownedTab.Value.Id, token).ConfigureAwait(false);
            await session.ResumeBackgroundPageAsync(token).ConfigureAwait(false);
            var disposition = await session.EvaluateStringAsync(OwnershipScript(origin), token).ConfigureAwait(false);
            if (disposition == "released")
            {
                ForgetOwnedTab();
                return Unavailable("사용 중인 탭은 그대로 두고 다음 주기에 조회용 탭을 준비합니다.");
            }
            if (disposition is not ("owned" or "loading"))
                return Unavailable($"{office.Name} 교데통 로그인 상태를 확인해 주세요.");
            return await ReadListsAsync(session, origin, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            AppLogger.Info("EducationData", $"교데통 조회 화면 확인 실패 ({exception.GetType().Name})");
            return Unavailable("교데통 조회 화면에 연결하지 못했습니다.");
        }
        finally { gate.Release(); }
    }

    public async Task CloseAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { await CloseOwnedTabAsync().ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private async Task CloseOwnedTabAsync()
    {
        if (ownedTab is not { } tab) return;
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            var targets = await DevToolsDiscovery.GetTargetsAsync(tab.Port, cleanup.Token).ConfigureAwait(false);
            var target = targets.FirstOrDefault(t => t.Id == tab.Id);
            if (target is null || (!IsServiceTarget(target, tab.Origin) && target.Url != "about:blank")) return;
            if (IsServiceTarget(target, tab.Origin))
            {
                await using var session = await DevToolsSession.ConnectAsync(tab.Port, tab.Id, cleanup.Token).ConfigureAwait(false);
                var disposition = await session.EvaluateStringAsync(OwnershipScript(tab.Origin), cleanup.Token).ConfigureAwait(false);
                if (disposition != "owned") return;
            }
            await DevToolsSession.CloseTargetAsync(tab.Port, tab.Id, cleanup.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            AppLogger.Info("EducationData", $"조회용 탭 정리 응답을 받지 못했습니다 ({exception.GetType().Name}).");
        }
        finally
        {
            ForgetOwnedTab();
        }
    }

    private void ForgetOwnedTab()
    {
        if (ownedTab is { } tab) EducationDataMonitorTabs.Remove(tab.Port, tab.Id);
        ownedTab = null;
        confirmedRequestsScope = confirmedResultsScope = null;
    }

    // If a user adopts the helper tab, its new purpose takes precedence over monitoring.
    private static string OwnershipScript(string origin) => $$"""
        (() => {
          if (location.href === 'about:blank') return 'loading';
          if (!location.href.startsWith({{JsonSerializer.Serialize(origin + "/")}}) || location.pathname !== '/taskPotlMain') return 'unavailable';
          const key = Symbol.for('OneClickPortal.EducationDataApprovalMonitor');
          if (!window[key]) {
            const state = { adopted: false };
            window[key] = state;
            window.addEventListener('focus', () => { if (document.visibilityState === 'visible') state.adopted = true; });
          }
          if (document.visibilityState === 'visible' && document.hasFocus()) window[key].adopted = true;
          return window[key].adopted ? 'released' : 'owned';
        })()
        """;

    private static EducationDataApprovalReadResult Unavailable(string message) => new(null, null, null, message);

    private async Task<EducationDataApprovalReadResult> ReadListsAsync(DevToolsSession session, string origin, CancellationToken token)
    {
        var incoming = await ReadViewAsync(session, origin, true, token).ConfigureAwait(false);
        var outgoing = await ReadViewAsync(session, origin, false, token).ConfigureAwait(false);
        if (incoming is null && confirmedRequestsScope is null)
        {
            await Task.Delay(250, token).ConfigureAwait(false);
            incoming = await ReadViewAsync(session, origin, true, token).ConfigureAwait(false);
        }
        if (outgoing is null && confirmedResultsScope is null)
        {
            await Task.Delay(250, token).ConfigureAwait(false);
            outgoing = await ReadViewAsync(session, origin, false, token).ConfigureAwait(false);
        }
        // A newly mounted app can transiently report a completed zero-row
        // search while its startup lookup is still binding. Revisit the view and
        // establish each account's baseline only from two matching full searches.
        if (incoming is { } firstIn && firstIn.Scope != confirmedRequestsScope)
        {
            incoming = await ConfirmInitialAsync(session, origin, true, firstIn, token).ConfigureAwait(false);
            confirmedRequestsScope = incoming?.Scope;
        }
        if (outgoing is { } firstOut && firstOut.Scope != confirmedResultsScope)
        {
            outgoing = await ConfirmInitialAsync(session, origin, false, firstOut, token).ConfigureAwait(false);
            confirmedResultsScope = outgoing?.Scope;
        }
        if (incoming is not null && outgoing is not null && incoming.Value.Scope != outgoing.Value.Scope)
            return Unavailable("조회 중 로그인 계정 또는 기관이 변경되었습니다.");
        if (incoming is null && outgoing is null)
            return Unavailable("교데통에서 내부승인 요청과 처리 목록을 확인하지 못했습니다.");
        var status = incoming is not null && outgoing is not null ? "요청과 처리 결과를 확인했습니다."
            : incoming is not null ? "받은 요청을 확인했습니다. 처리 결과 목록은 확인하지 못했습니다."
                           : "처리 결과를 확인했습니다. 받은 요청 목록은 확인하지 못했습니다.";
        return new(incoming?.Scope ?? outgoing?.Scope, incoming?.Rows.Select(row => row.Id).ToArray(), outgoing?.Rows, status);
    }

    private static async Task<(string Scope, IReadOnlyList<EducationDataApprovalResult> Rows)?> ConfirmInitialAsync(
        DevToolsSession session, string origin, bool incoming, (string Scope, IReadOnlyList<EducationDataApprovalResult> Rows) first,
        CancellationToken token)
    {
        var transientRetried = false;
        for (var repeat = 0; repeat < 2; repeat++)
        {
            var next = await ReadViewAsync(session, origin, incoming, token).ConfigureAwait(false);
            if (next is null && !transientRetried)
            {
                transientRetried = true;
                await Task.Delay(250, token).ConfigureAwait(false);
                next = await ReadViewAsync(session, origin, incoming, token).ConfigureAwait(false);
            }
            if (next is not { } snapshot || snapshot.Scope != first.Scope) return null;
            if (first.Rows.Count == snapshot.Rows.Count && first.Rows.ToHashSet().SetEquals(snapshot.Rows)) return snapshot;
            first = snapshot;
        }
        return null;
    }

    private static async Task<(string Scope, IReadOnlyList<EducationDataApprovalResult> Rows)?> ReadViewAsync(
        DevToolsSession session, string origin, bool incoming, CancellationToken token)
    {
        // Navigate only the app-created observation tab. Each menu visit initiates the site's normal list query.
        for (var attempt = 0; attempt < 28; attempt++)
        {
            var value = await session.EvaluateAsync(ViewScript(origin, incoming, "open"), userGesture: true, cancellationToken: token).ConfigureAwait(false);
            if (value.ValueKind == JsonValueKind.String && value.GetString() == "opened") break;
            if (value.ValueKind != JsonValueKind.String || value.GetString() != "loading" || attempt == 27) return default;
            await Task.Delay(200, token).ConfigureAwait(false);
        }
        int? total = null;
        string? scope = null;
        var items = new List<EducationDataApprovalResult>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 1; page <= MaxRows; page++)
        {
            JsonElement value = default;
            for (var attempt = 0; attempt < 28; attempt++)
            {
                value = await session.EvaluateAsync(ViewScript(origin, incoming, "read", page), userGesture: true, cancellationToken: token).ConfigureAwait(false);
                if (value.ValueKind != JsonValueKind.String || value.GetString() != "loading") break;
                await Task.Delay(200, token).ConfigureAwait(false);
            }
            if (!TryReadList(value, out var seenScope, out var rows)
                || !value.TryGetProperty("total", out var count) || !count.TryGetInt32(out var size)
                || size < 0 || size > MaxRows || total.HasValue && size != total || scope != null && scope != seenScope
                || rows.Any(row => !ids.Add(row.Id))) return null;
            scope = seenScope;
            total = size;
            items.AddRange(rows);
            if (items.Count == total) return (scope, items);
            if (items.Count > total || rows.Count == 0) return null;
        }
        return default;
    }

    // Both the monitor and a user navigation follow the same internal approval header
    // link. The adjacent authorization section also has buttons labeled 요청 and 처리.
    internal const string OpenInternalApprovalMenuScript = """
        const boxes = Array.from(document.querySelectorAll('.status-box')).filter(visible);
        if (boxes.length !== 1) return 'loading';
        const items = Array.from(boxes[0].querySelectorAll('.cl-output,.cl-button[role="button"]')).filter(visible);
        const starts = items.map((el,i) => text(el) === '내부승인(' ? i : -1).filter(i => i !== -1);
        if (starts.length !== 1) return 'unavailable';
        const end = items.findIndex((el,i) => i > starts[0] && text(el) === ')');
        if (end < 0) return 'unavailable';
        const section = items.slice(starts[0]+1,end);
        if (section.some(el => text(el).endsWith('('))) return 'unavailable';
        const name = incoming ? /^처리\d+$/ : /^요청\d+$/;
        const links = section.filter(el => el.matches('[role="button"]') && name.test(text(el))
          && !el.disabled && el.getAttribute('aria-disabled') !== 'true');
        if (links.length !== 1) return 'unavailable';
        links[0].click();
        return 'opened';
        """;

    // Observed on the Jeonbuk UI: m01 lists the signed-in user's requests and their results.
    // m02 lists decisions assigned to this user. Only the regular search button may be clicked.
    internal static string ViewScript(string origin, bool incoming, string operation, int page = 1) => $$"""
        (async () => {
          try {
            const incoming = {{(incoming ? "true" : "false")}};
            const operation = {{JsonSerializer.Serialize(operation)}};
            const page = {{page}};
            if (location.href === 'about:blank') return 'loading';
            if (!location.href.startsWith({{JsonSerializer.Serialize(origin + "/")}}) || location.pathname !== '/taskPotlMain') return 'unavailable';
            if (globalThis[Symbol.for('OneClickPortal.EducationDataApprovalMonitor')]?.adopted
                || document.visibilityState === 'visible' && document.hasFocus()) return 'busy';
            const visible = el => {
              const rect = el.getBoundingClientRect();
              return rect.width > 0 && rect.height > 0 && getComputedStyle(el).visibility === 'visible'
                && !el.closest('[hidden],[inert],[aria-hidden="true"]');
            };
            const text = el => (el.innerText || el.textContent || '').replace(/\s+/g, '');
            const platform = globalThis.cpr?.core?.Platform?.INSTANCE;
            const apps = () => Object.values(platform?.getAllRunningAppInstances?.() || {}).filter(a => !a.disposed);
            const oneApp = id => { const matches = apps().filter(a => a.app?.id === id); return matches.length === 1 ? matches[0] : null; };
            const root = oneApp('in/main/in_cof_cofmn01_m01');
            const identity = () => {
              const session = root?.lookup('dmSession');
              const user = String(session?.getValue('userId') || '').trim();
              const office = String(session?.getValue('ognzCd') || '').trim();
              return user && office ? JSON.stringify([location.origin, user, office]) : '';
            };
            const account = identity();
            if (!account) return 'loading';
            if (Array.from(document.querySelectorAll('[role="dialog"],.cl-dialog')).some(visible)) return 'busy';
            const expected = 'in/myw/myw/mb/in_myw_mywmb01_' + (incoming ? 'm02' : 'm01');
            const other = 'in/myw/myw/mb/in_myw_mywmb01_' + (incoming ? 'm01' : 'm02');
            if (operation === 'open') {
              const active = oneApp(expected);
              // A repeat search of the same mounted view should not restart its initial lookup.
              if (active?.lookup('grdMain')?.dataSet?.id === 'dsInerAprv'
                && active.lookup('btnSearch')?.text === '조회' && !oneApp(other)) return 'opened';
              {{OpenInternalApprovalMenuScript}}
            }
            const app = oneApp(expected);
            if (!app || oneApp(other)) return 'loading';
            const data = app.lookup('grdMain')?.dataSet;
            const query = app.lookup('subMain');
            const button = app.lookup('btnSearch');
            const params = app.lookup('dmSearch');
            const pages = app.lookup('dmPageInfo');
            if (!query || query.status !== 'IDLE' || button?.text !== '조회' || !params || !pages || data?.id !== 'dsInerAprv') return 'loading';
            // The request screen may initialize with two specific progress states selected.
            // Clear that bound checkbox group on our own tab so the query covers every result.
            if (!incoming && page === 1 && String(params.getValue('aprvPrgrsSttsCd') ?? '').trim()) {
              const filter = app.lookup('searchAprvPrgrsSttsCd');
              if (filter?.type !== 'checkboxgroup') return 'unavailable';
              filter.value = '';
            }
            const broadSearch = () => (incoming
              ? ['taskSeCd','dmndTtl','atrzSeCd','rqstrNm','ognzNm','searchSDt','searchEDt','aprvSDt','aprvEDt']
              : ['taskSeCd','dmndTtl','aprvPrgrsSttsCd']).every(name => !String(params.getValue(name) ?? '').trim());
            if (!broadSearch()) return 'unavailable';
            const names = data.getColumnNames?.() || [];
            if (!names.includes('dmndId') || (!incoming && !names.includes('aprvPrgrsSttsNm'))) return 'unavailable';
            if (incoming) {
              const filter = app.lookup('searchAprvPrcsSeCd');
              if (filter?.getItemByValue('W')?.label !== '대기') return 'unavailable';
              if (page === 1 && filter.value !== 'W') filter.selectItemByValue('W');
              if (filter.value !== 'W' || params.getValue('aprvPrcsSeCd') !== 'W') return 'unavailable';
            }
            let action = () => button.click();
            const index = app.lookup('pageIndexer')?.getEmbeddedAppInstance()?.lookup('pageIndex');
            const previous = Number(pages.getValue('pageNo'));
            if (page > 1 || previous > 1) {
              if (index?.type !== 'pageindexer' || Number(index.currentPageIndex) !== previous
                  || (page > 1 && (previous !== page-1 || !(page <= Number(index.lastPageIndex))))) return 'unavailable';
              action = () => {
                index.currentPageIndex = page;
                index.dispatchEvent(new cpr.events.CSelectionEvent('selection-change', {oldSelection:[previous],newSelection:[page]}));
              };
            }
            const ok = await new Promise(resolve => {
              let sent, succeeded, timer;
              const successEvent = () => { succeeded = query.xhr; };
              const failed = () => finish(false);
              const done = () => finish(succeeded && succeeded === query.xhr && (!sent || sent === succeeded)
                && query.isSuccess() && succeeded.status === 200);
              const handlers = [['submit-success',successEvent],['submit-error',failed],['submit-timeout',failed],['submit-done',done]];
              const finish = value => {
                clearTimeout(timer);
                for (const [name,handler] of handlers) query.removeEventListener(name,handler);
                resolve(value);
              };
              for (const [name,handler] of handlers) query.addEventListener(name,handler);
              timer = setTimeout(failed, 6000);
              try { action(); sent = query.xhr; } catch { failed(); }
            });
            if (!ok || oneApp(expected) !== app || identity() !== account || app.lookup('grdMain')?.dataSet !== data
                || !broadSearch() || incoming && params.getValue('aprvPrcsSeCd') !== 'W') return 'unavailable';
            const size = data.getRowCount();
            const integer = value => /^\d+$/.test(String(value)) ? Number(value) : NaN;
            const total = integer(pages.getValue('recordsTotal')), limit = integer(pages.getValue('recordCountPerPage'));
            if (!Number.isInteger(size) || size < 0 || size > 1000 || !Number.isInteger(total) || total > 1000
               || !Number.isInteger(limit) || limit < 1 || integer(pages.getValue('pageNo')) !== page
               || !index || integer(index.totalRowCount) !== total || integer(index.currentPageIndex) !== page
               || size !== Math.min(limit, total - (page-1)*limit)) return 'unavailable';
            const digest = async v => {
              const bytes = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(v));
              return Array.from(new Uint8Array(bytes), b => b.toString(16).padStart(2,'0')).join('');
            };
            const raw = [], keys = new Set();
            for (let i=0;i<size;i++) {
              const id = String(data.getValue(i,'dmndId') ?? '').trim();
              const displayed = incoming ? '대기' : String(data.getValue(i,'aprvPrgrsSttsNm') ?? '').trim();
              const status = ({'승인완료':'승인','반려완료':'반려','승인대기':'대기','승인요청':'대기','승인진행중':'대기'})[displayed] ?? displayed;
              if (!id || id.length > 256 || keys.has(id) || !['대기','승인','반려','회수'].includes(status)) return 'unavailable';
              keys.add(id);
              raw.push([id,status]);
            }
            const rows = await Promise.all(raw.map(async ([id,status]) => ({id:await digest(id),status})));
            return {scope: await digest(account), total, rows};
          } catch { return 'unavailable'; }
        })()
        """;

    private static bool IsServiceTarget(DevToolsTarget target, string origin) => target.Type == "page"
        && Uri.TryCreate(target.Url, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0
        && uri.AbsolutePath == "/taskPotlMain"
        && string.Equals(uri.GetLeftPart(UriPartial.Authority), origin, StringComparison.OrdinalIgnoreCase);

    private static bool IsDigest(string? value) => value is { Length: 64 }
        && value.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool TryReadList(JsonElement value, out string scope,
        out IReadOnlyList<EducationDataApprovalResult> rows)
    {
        scope = string.Empty;
        rows = [];
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("scope", out var identity) || identity.ValueKind != JsonValueKind.String
            || !IsDigest(identity.GetString()) || !value.TryGetProperty("rows", out var list)
            || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxRows) return false;
        var items = new List<EducationDataApprovalResult>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in list.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("id", out var id)
                || id.ValueKind != JsonValueKind.String || !IsDigest(id.GetString()) || !keys.Add(id.GetString()!)
                || !row.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String
                || status.GetString() is not ("대기" or "승인" or "반려" or "회수")) return false;
            items.Add(new EducationDataApprovalResult(id.GetString()!, status.GetString()!));
        }
        scope = identity.GetString()!;
        rows = items;
        return true;
    }
}
