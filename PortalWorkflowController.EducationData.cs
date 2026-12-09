using System.Text.Json;

namespace BrowserThumbnailPrototype;

internal static class EducationDataMonitorTabs
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, string), byte> Owned = new();
    public static void Add(int port, string id) => Owned.TryAdd((port, id), 0);
    public static void Remove(int port, string id) => Owned.TryRemove((port, id), out _);
    public static bool Contains(int port, string id) => Owned.ContainsKey((port, id));
}

internal sealed partial class PortalWorkflowController
{
    public async Task<bool> TryPrepareEducationDataAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_educationOffice.SupportsEducationDataNotifications) return false;

        using var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        setup.CancelAfter(TimeSpan.FromSeconds(8));
        var token = setup.Token;
        try
        {
            var targets = await DevToolsDiscovery.GetTargetsAsync(_devToolsPort, token);
            if (targets.Any(target => IsEducationDataPage(target, null))) return true;

            var portals = targets.Where(target => target.Type == "page"
                && Uri.TryCreate(target.Url, UriKind.Absolute, out var uri)
                && uri.UserInfo.Length == 0 && _educationOffice.PortalUri.IsBaseOf(uri)).ToArray();
            if (portals.Length != 1)
            {
                AppLogger.Info("Connection", $"교데통 메뉴를 확인할 전북 업무포털 탭을 정하지 못했습니다 (포털 탭 {portals.Length}개).");
                return false;
            }

            await using var session = await DevToolsSession.ConnectAsync(_devToolsPort, portals[0].Id, token);
            var menu = await session.EvaluateStringAsync(EducationDataPortalMenuScript(false), token);
            if (string.IsNullOrEmpty(menu))
            {
                AppLogger.Info("Connection", "전북 업무포털에서 실행할 교데통 메뉴를 하나로 확인하지 못했습니다.");
                return false;
            }

            // The actual portal link can identify an existing service tab even if its title changed.
            var menuHost = menu == "button" ? null : menu;
            targets = await DevToolsDiscovery.GetTargetsAsync(_devToolsPort, token);
            if (targets.Any(target => IsEducationDataPage(target, menuHost))) return true;

            var opened = await session.EvaluateBooleanAsync(EducationDataPortalMenuScript(true, menu), true, token);
            if (!opened) return false;
            AppLogger.Info("Connection", "전북 업무포털의 교데통 메뉴를 실행했습니다.");
            while (true)
            {
                targets = await DevToolsDiscovery.GetTargetsAsync(_devToolsPort, token);
                if (targets.Any(target => IsEducationDataPage(target, menuHost))) return true;
                await Task.Delay(300, token);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppLogger.Info("Connection", $"교데통 탭을 확인하지 못했습니다 ({exception.GetType().Name}).");
            return false;
        }
    }

    private bool IsEducationDataPage(DevToolsTarget target, string? menuHost)
    {
        if (target.Type != "page" || EducationDataMonitorTabs.Contains(_devToolsPort, target.Id)
            || !Uri.TryCreate(target.Url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || !uri.Host.EndsWith(".edmgr.kr", StringComparison.OrdinalIgnoreCase)) return false;
        // Match an observed regional service tab even while it displays login or an inner work page.
        if (uri.Host.Equals($"{_educationOffice.Code}.edmgr.kr", StringComparison.OrdinalIgnoreCase)) return true;
        if (!uri.Host.Equals(menuHost, StringComparison.OrdinalIgnoreCase)) return false;
        var firstLabel = uri.Host.Split('.')[0];
        return !EducationOfficeCatalog.All.Any(office => !office.SupportsEducationDataNotifications
            && office.Code.Equals(firstLabel, StringComparison.OrdinalIgnoreCase));
    }

    // Inspect and click through the same selector so a changed or ambiguous menu fails closed.
    internal static string EducationDataPortalMenuScript(bool click, string? expectedMenu = null) => $$"""
        (() => {
          if (location.origin !== 'https://jbe.eduptl.kr') return '';
          const click = {{(click ? "true" : "false")}};
          const expectedMenu = {{JsonSerializer.Serialize(expectedMenu)}};
          const otherOffices = {{JsonSerializer.Serialize(EducationOfficeCatalog.All.Where(office => !office.SupportsEducationDataNotifications).Select(office => office.Code))}};
          const names = ['교육행정데이터통합관리', '교육행정데이터통합관리시스템', '교데통',
            '교육행정데이터통합관리(교데통)', '교육행정데이터통합관리시스템(교데통)',
            '교데통(교육행정데이터통합관리)', '교데통(교육행정데이터통합관리시스템)'];
          const normalize = value => (value || '').replace(/\s+/g, '').replace(/\(새창(?:열림|열기)?\)$/, '');
          const visible = el => {
            const rect = el.getBoundingClientRect();
            const style = el.ownerDocument.defaultView.getComputedStyle(el);
            return rect.width > 0 && rect.height > 0 && style.display !== 'none'
              && style.visibility === 'visible' && !el.closest('[hidden],[inert],[aria-hidden="true"]');
          };
          const matches = [];
          const visit = doc => {
            for (const el of doc.querySelectorAll('a,button,input[type="button"],[role="button"],[role="menuitem"],[onclick],.menuBtn')) {
              if (!visible(el) || el.disabled || el.getAttribute('aria-disabled') === 'true') continue;
              const label = el.innerText?.trim() || el.getAttribute('aria-label') || el.value || el.title
                || el.querySelector('img[alt]')?.alt;
              if (!names.includes(normalize(label))) continue;
              const link = el.closest('a[href]');
              const href = link?.getAttribute('href');
              let host = '';
              let navigation = false;
              if (href) {
                let url;
                try { url = new URL(href, doc.baseURI); } catch { continue; }
                if (url.username || url.password) continue;
                navigation = url.protocol === 'https:' && !href.trimStart().startsWith('#');
                if (url.protocol !== 'javascript:' && url.origin !== location.origin) {
                  if (url.protocol !== 'https:' || !url.hostname.endsWith('.edmgr.kr')
                      || url.port || otherOffices.includes(url.hostname.split('.')[0])) continue;
                  host = url.hostname;
                }
              }
              // A labeled tile and its child icon can both match the same link.
              if (!link || !matches.some(candidate => candidate.link === link))
                matches.push({ el, link, host, navigation });
            }
            for (const frame of doc.querySelectorAll('iframe,frame')) {
              if (!visible(frame)) continue;
              try {
                if (frame.contentDocument && frame.contentWindow.location.origin === location.origin)
                  visit(frame.contentDocument);
              } catch { /* Cross-origin frames are outside the portal. */ }
            }
          };
          visit(document);
          const actions = matches.filter(item => !matches.some(other => item !== other && item.el.contains(other.el)));
          if (actions.length !== 1) return '';
          const { el, link, host, navigation } = actions[0];
          const identity = host || 'button';
          if (!click) return identity;
          if (expectedMenu && identity !== expectedMenu) return false;
          // Both direct service links and portal redirects must leave the signed-in portal available.
          const target = link?.getAttribute('target');
          if (navigation && (!target || ['_self', '_top', '_parent'].includes(target.toLowerCase()))) link.target = '_blank';
          try { el.click(); }
          finally {
            if (link && link.getAttribute('target') !== target) {
              if (target === null) link.removeAttribute('target');
              else link.setAttribute('target', target);
            }
          }
          return true;
        })()
        """;
}
