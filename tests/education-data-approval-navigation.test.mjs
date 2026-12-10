import test, { before, after } from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { webcrypto } from 'node:crypto';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { copyFile, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { basename, dirname, join, resolve } from 'node:path';
import { tmpdir } from 'node:os';

const run = promisify(execFile);
const source = file => new URL('../' + file, import.meta.url);
let dir, assembly, scripts;
async function invoke(...args) {
  const result = await run('dotnet', args, { timeout: 90_000 })
    .catch(error => { throw new Error([error.message, error.stdout, error.stderr].join('\n')); });
  return result.stdout;
}
before(async () => {
  dir = await mkdtemp(join(tmpdir(), 'oneclick-education-navigation-'));
  const files = ['NotificationCenterForm.cs', 'NotificationCenter.cs', 'EducationOffice.cs',
    'EducationDataApprovalReader.cs', 'PortalWorkflowController.EducationDataNavigation.cs',
    'PortalWorkflowController.EducationData.cs'];
  for (const file of files) await copyFile(source(file), join(dir, file));
  const controller = await readFile(source('PortalWorkflowController.cs'), 'utf8');
  const notifications = await readFile(source('MainForm.Notifications.cs'), 'utf8');
  const present = controller.match(/private static async Task PrepareBrowserForUserAsync\([\s\S]*?\n    \}/);
  const route = notifications.match(/private Task<bool> OpenEducationDataNotificationAsync\([\s\S]*?\n    \}/);
  assert.ok(present && route);
  await writeFile(join(dir, 'Probe.cs'), probe.replace('/* PRODUCTION_PRESENTATION */', present[0])
    .replace('/* PRODUCTION_ROW_ROUTING */', route[0]));
  await writeFile(join(dir, 'Probe.csproj'), '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0-windows</TargetFramework><UseWindowsForms>true</UseWindowsForms><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>');
  await invoke('build', join(dir, 'Probe.csproj'), '-c', 'Release', '--nologo');
  assembly = join(dir, 'bin', 'Release', 'net8.0-windows', 'Probe.dll');
  scripts = JSON.parse(await invoke(assembly, 'scripts'));
});
after(async () => {
  if (!dir) return;
  assert.equal(dirname(resolve(dir)), resolve(tmpdir()));
  assert.ok(basename(dir).startsWith('oneclick-education-navigation-'));
  await rm(dir, { recursive: true, force: true });
});

test('both real alert rows stay unread until their navigation succeeds and then clear only the clicked item', async () => {
  assert.match(await invoke(assembly, 'rows', join(dir, 'alerts.json')), /rows passed/);
  const routes = await readFile(source('MainForm.Notifications.cs'), 'utf8');
  const dispatch = await readFile(source('PortalWorkflowController.cs'), 'utf8');
  const main = await readFile(source('MainForm.cs'), 'utf8');
  assert.match(main, /BrowserForeground\.GrantToBrowser\(_sourceWindow, _devToolsPort\.Value,/);
  assert.match(routes, /OpenEducationDataSourceAsync\s*=\s*OpenEducationDataNotificationAsync/);
  for (const [task, incoming] of [['EducationDataIncoming', 'true'], ['EducationDataOutgoing', 'false']])
    assert.match(dispatch, new RegExp('PortalTaskKind\\.' + task + ' => OpenEducationDataApprovalAsync\\((?:incoming: )?' + incoming + ','));
});

test('both alerts stay in the existing user tab and never launch another tab, even when only the portal or a monitor is open', async () => {
  assert.match(await invoke(assembly, 'targets'), /target checks passed/);
});

function navigationPage({ stage, hiddenStage = false, modal, monitor, duplicate, signedIn = true, user = 'same-user', office = 'school', region = 'jbe', tabVisible = true, tabFocused = false } = {}) {
  const clicks = [];
  const element = (label, action) => ({
    innerText: label,
    closest: () => null,
    getBoundingClientRect: () => ({ width: 50, height: 20 }),
    getAttribute: () => null,
    matches: selector => selector === '[role="button"]' && Boolean(action),
    click() { clicks.push(action); },
  });
  const items = [
    element('권한('), element('요청 1', 'permission-request'), element('처리 1', 'permission-process'), element(')'),
    element('내부승인('), element('요청 12', 'internal-request'), element('처리 0', 'internal-process'),
    ...(duplicate ? [element('요청 1', 'duplicate-request')] : []), element(')'), element('승인', 'approve'),
  ];
  const box = { ...element(''), querySelectorAll: selector => selector === '.cl-output,.cl-button[role="button"]' ? items : [] };
  const rendered = new Map();
  function app(name, hidden) {
    const controls = {
      grdMain: { uuid: name + '-grid', dataSet: { id: 'dsInerAprv' } },
      btnSearch: { uuid: name + '-search', text: '조회', click: () => clicks.push('query') },
    };
    for (const control of Object.values(controls)) {
      const el = element(control.text ?? '');
      el.getAttribute = key => key === 'data-usr-uuid' ? control.uuid : null;
      if (hidden) el.getBoundingClientRect = () => ({ width: 0, height: 0 });
      rendered.set(control.uuid, el);
    }
    return { app: { id: 'in/myw/myw/mb/in_myw_mywmb01_' + name }, lookup: key => controls[key] };
  }
  const root = { app: { id: 'in/main/in_cof_cofmn01_m01' }, lookup: () => ({
    getValue: key => signedIn ? ({ userId: user, ognzCd: office })[key] : '',
  }) };
  const apps = [root, ...(stage ? [app(stage, hiddenStage)] : [])];
  const context = vm.createContext({
    location: new URL('https://' + region + '.edmgr.kr/taskPotlMain'),
    cpr: { core: { Platform: { INSTANCE: { getAllRunningAppInstances: () => apps } } } },
    crypto: webcrypto, TextEncoder,
    document: {
      visibilityState: tabVisible ? 'visible' : 'hidden',
      hasFocus: () => tabFocused,
      querySelectorAll(selector) {
        if (selector === '.status-box') return [box];
        if (selector === '[data-usr-uuid]') return Array.from(rendered.values());
        return modal ? [element('dialog')] : [];
      },
      getElementById: () => null,
    },
    getComputedStyle: () => ({ visibility: 'visible' }),
  });
  if (monitor) context[Symbol.for('OneClickPortal.EducationDataApprovalMonitor')] = { adopted: false };
  return { clicks, context, mount(name) { apps.splice(1, apps.length, app(name)); },
    addCached(name, hidden = true) { apps.push(app(name, hidden)); },
    evaluate: (script, selectedRegion = region) => vm.runInContext(scripts[selectedRegion][script], context) };
}

test('received requests open 처리 and outgoing result changes open 요청, including on zero counts', () => {
  for (const [open, inspect, destination, wanted, opposite] of [
    ['openIncoming', 'incoming', 'internal-process', 'm02', 'm01'],
    ['openOutgoing', 'outgoing', 'internal-request', 'm01', 'm02'],
  ]) {
    const page = navigationPage({ stage: opposite });
    assert.equal(page.evaluate(inspect), 'waiting');
    assert.equal(page.evaluate(open), 'opened');
    assert.equal(page.evaluate(inspect), 'waiting');
    page.mount(wanted);
    assert.equal(page.evaluate(inspect), 'selected');
    assert.equal(page.evaluate(open), 'selected');
    assert.deepEqual(page.clicks, [destination]);
  }
});

test('approval clicks navigate within their own office and reject another office in all 17 regions', async () => {
  const regions = Object.keys(scripts);
  assert.equal(regions.length, 17);
  const scopes = new Set();
  for (const region of regions) {
    const page = navigationPage({ region });
    const wrongRegion = region === 'jbe' ? 'gbe' : 'jbe';
    const { scope } = await page.evaluate('inspectTab');
    assert.ok(scope, region);
    scopes.add(scope);
    assert.equal((await page.evaluate('inspectTab', wrongRegion)).scope, '', region);
    for (const action of ['openIncoming', 'openOutgoing']) assert.equal(page.evaluate(action, wrongRegion), 'login', region);
    assert.deepEqual(page.clicks, [], region);
    for (const [action, view, inspect] of [['openIncoming', 'm02', 'incoming'], ['openOutgoing', 'm01', 'outgoing']]) {
      assert.equal(page.evaluate(action), 'opened', region);
      page.mount(view);
      assert.equal(page.evaluate(inspect), 'selected', region);
    }
    assert.deepEqual(page.clicks, ['internal-process', 'internal-request'], region);
  }
  assert.equal(scopes.size, regions.length);
});

test('a cached hidden list cannot confirm arrival and a visible destination remains valid beside a hidden list', () => {
  const page = navigationPage({ stage: 'm02', hiddenStage: true });
  assert.equal(page.evaluate('incoming'), 'waiting');
  assert.equal(page.evaluate('openIncoming'), 'opened');
  page.mount('m02');
  page.addCached('m01');
  assert.equal(page.evaluate('incoming'), 'selected');
  assert.deepEqual(page.clicks, ['internal-process']);

  const ambiguous = navigationPage({ stage: 'm01' });
  ambiguous.addCached('m02', false);
  assert.equal(ambiguous.evaluate('openIncoming'), 'unavailable');
  assert.deepEqual(ambiguous.clicks, []);
});

test('tab inspection reports account, visibility and focus independently of the displayed list', async () => {
  const active = navigationPage({ stage: 'm02', tabFocused: true });
  const first = await active.evaluate('inspectTab');
  assert.ok(first.scope && first.visible && first.focused);
  assert.ok(!first.scope.includes('same-user') && !first.scope.includes('school'));
  const hidden = await navigationPage({ stage: 'm02', hiddenStage: true, tabVisible: false }).evaluate('inspectTab');
  assert.equal(hidden.scope, first.scope);
  assert.equal(hidden.visible, false);
  assert.equal(hidden.focused, false);
  const visible = await navigationPage({ stage: 'm01' }).evaluate('inspectTab');
  assert.equal(visible.visible, true);
  assert.equal(visible.focused, false);
  for (const config of [{ user: 'different-account' }, { office: 'another-school' }]) {
    const distinct = await navigationPage(config).evaluate('inspectTab');
    assert.ok(distinct.scope && distinct.scope !== first.scope);
  }
  const loggedOut = await navigationPage({ signedIn: false }).evaluate('inspectTab');
  assert.equal(loggedOut.scope, '');
  assert.deepEqual(active.clicks, []);
});

test('a monitor, dialog, expired session or duplicate header button stops list navigation without any click', () => {
  for (const [options, expected] of [
    [{ monitor: true }, 'monitor'], [{ modal: true }, 'busy'], [{ signedIn: false }, 'login'], [{ duplicate: true }, 'unavailable'],
  ]) {
    const page = navigationPage(options);
    assert.equal(page.evaluate('openOutgoing'), expected);
    assert.deepEqual(page.clicks, []);
  }
  const page = navigationPage();
  for (const url of ['https://cne.edmgr.kr/taskPotlMain', 'https://user@jbe.edmgr.kr/taskPotlMain']) {
    page.context.location = new URL(url);
    assert.equal(page.evaluate('openIncoming'), 'login');
  }
  assert.deepEqual(page.clicks, []);
});

const probe = String.raw`
using System.Reflection;
using System.Text.Json;
namespace BrowserThumbnailPrototype;

class Probe
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args[0] == "scripts")
        {
            Console.WriteLine(JsonSerializer.Serialize(EducationOfficeCatalog.All.ToDictionary(office => office.Code, office => new {
                incoming = PortalWorkflowController.EducationDataApprovalNavigationScript(office, true, false),
                openIncoming = PortalWorkflowController.EducationDataApprovalNavigationScript(office, true, true),
                outgoing = PortalWorkflowController.EducationDataApprovalNavigationScript(office, false, false),
                openOutgoing = PortalWorkflowController.EducationDataApprovalNavigationScript(office, false, true),
                inspectTab = PortalWorkflowController.EducationDataTabInspectionScript(office)
            })));
        }
        else if (args[0] == "rows") RunRows(args[1]);
        else RunTargets().GetAwaiter().GetResult();
    }
    internal static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    static void RunRows(string path)
    {
        ApplicationConfiguration.Initialize();
        var center = new NotificationCenter(path);
        center.ObserveEducationDataApprovals("example", [], [new("sent","대기")], officeCode: "gbe");
        center.ObserveEducationDataApprovals("example", ["received"], [new("sent","승인")], officeCode: "gbe");
        Fixture.Office = EducationOfficeCatalog.GetByCode("gbe");
        const BindingFlags binding = BindingFlags.Instance | BindingFlags.NonPublic;
        using var form = new NotificationCenterForm(center) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        var list = (ListBox)typeof(NotificationCenterForm).GetField("_list", binding)!.GetValue(form)!;
        var mouseClick = typeof(Control).GetMethod("OnMouseClick", binding)!;
        void Click(int position)
        {
            var rect = list.GetItemRectangle(position);
            mouseClick.Invoke(list, [new MouseEventArgs(MouseButtons.Left, 1, rect.Left + 1, rect.Top + 1, 0)]);
        }
        var route = new RowRouting();
        form.OpenEducationDataSourceAsync = route.Open;
        foreach (var kind in new[] {NotificationKind.EducationDataRequest, NotificationKind.EducationDataResult})
        {
            int position = center.Entries.Where(e => !e.IsRead).ToList().FindIndex(e => e.Kind == kind);
            Check(position >= 0 && list.Items.Count == center.UnreadCount,
                $"expected unread row missing ({kind}, position {position}, items {list.Items.Count}, unread {center.UnreadCount})");
            var entry = center.Entries.Single(e => e.Kind == kind);
            Check(entry.EducationOfficeCode == "gbe", "Gyeongbuk observation lost its region");
            foreach (var (connected, selected) in new[] { ("jbe", "jbe"), ("gbe", "jbe"), ("unknown", "gbe") }) {
                route.Connected = connected;
                AppPreferences.Selected = selected;
                route.LastNotice = null;
                Click(position);
                Application.DoEvents();
                Check(route.LastNotice?.Contains("경북") == true && !center.Entries.Single(e => e.Kind == kind).IsRead,
                    "mismatched region must leave the row unread with a Gyeongbuk connection notice");
            }
            route.Connected = AppPreferences.Selected = "gbe";
            route.LastNotice = null;
            Check(!route.Open(entry with { EducationOfficeCode = "unknown" }).GetAwaiter().GetResult()
                && route.LastNotice?.Contains("교육청") == true, "unknown source must not route to the connected office");
            var pending = new TaskCompletionSource<bool>();
            var routed = new List<PortalTaskKind>();
            var task = kind == NotificationKind.EducationDataRequest ? PortalTaskKind.EducationDataIncoming : PortalTaskKind.EducationDataOutgoing;
            route.Run = selected => { routed.Add(selected); return pending.Task; };
            Click(position);
            Click(position);
            Check(routed.SequenceEqual([task]) && !center.Entries.Single(e => e.Kind == kind).IsRead, "wrong route, lost row or duplicate open");
            pending.SetResult(false);
            Application.DoEvents();
            Check(!center.Entries.Single(e => e.Kind == kind).IsRead, "failure cleared alert");
            route.Run = selected => {
                routed.Add(selected);
                return Task.FromCanceled<bool>(new CancellationToken(canceled: true));
            };
            Click(position);
            Application.DoEvents();
            Check(!center.Entries.Single(e => e.Kind == kind).IsRead, "cancellation cleared alert");
            var controller = new PortalWorkflowController("gbe");
            var portal = new DevToolsTarget("portal", "page", "업무포털", Fixture.Office.PortalUri.AbsoluteUri);
            var monitor = new DevToolsTarget("foreign-monitor", "page", "교데통", Fixture.Office.EducationDataOrigin + "/taskPotlMain");
            Fixture.Tabs = [portal, monitor];
            Fixture.Actions.Clear();
            string? notice = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            route.Run = async selected => {
                routed.Add(selected);
                Fixture.ExpectedIncoming = selected == PortalTaskKind.EducationDataIncoming;
                try { return (await controller.OpenEducationDataApprovalAsync(Fixture.ExpectedIncoming, timeout.Token)).KeepActivatedBrowser; }
                catch (InvalidOperationException error) { notice = error.Message; return false; }
            };
            Click(position);
            Application.DoEvents();
            Check(notice?.Contains("교데통") == true && notice.Contains("탭") && !center.Entries.Single(e => e.Kind == kind).IsRead,
                "missing tab did not preserve the unread alert and explain the retry");
            Check(Fixture.Actions.Count == 0 && Fixture.Tabs.SequenceEqual([portal, monitor]), "alert click created or activated a tab");
            var userTab = monitor with { Id = "manually-opened" };
            Fixture.Tabs.Add(userTab);
            Click(position);
            while ((!center.Entries.Single(e => e.Kind == kind).IsRead || list.Items.Count != center.UnreadCount)
                && !timeout.IsCancellationRequested) {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            Application.DoEvents();
            Check(routed.SequenceEqual([task, task, task, task]) && center.Entries.Single(e => e.Kind == kind).IsRead,
                "retry after manually opening a user tab did not route and clear the row");
            Check(Fixture.Tabs.SequenceEqual([portal, monitor, userTab]) && Fixture.Actions.Last() == "confirmed manually-opened",
                "retry opened another tab or activated the monitor");
        }
        Console.WriteLine("rows passed");
    }
    static async Task RunTargets()
    {
        var service = new DevToolsTarget("user", "page", "교데통", "https://jbe.edmgr.kr/taskPotlMain");
        var portal = new DevToolsTarget("portal", "page", "업무포털", "https://jbe.eduptl.kr/main");
        var local = service with { Id = "local-monitor" };
        var foreign = service with { Id = "foreign-monitor" };
        var controller = new PortalWorkflowController("jbe");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        EducationDataMonitorTabs.Add(1, local.Id);
        try {
            async Task CheckChoice(string winner, bool incoming, string reason) {
                var tabsBefore = Fixture.Tabs.Select(t => t.Id).ToArray();
                Fixture.Actions.Clear();
                Fixture.ExpectedIncoming = incoming;
                var result = await controller.OpenEducationDataApprovalAsync(incoming, deadline.Token);
                Check(result.KeepActivatedBrowser && result.ForegroundWindow == new IntPtr(721) && Fixture.Actions.Contains("activate " + winner)
                    && Fixture.Actions.Contains("maximize " + winner) && Fixture.Actions.Last() == "confirmed " + winner, reason);
                Check(Fixture.Actions.Count(a => a == "open " + winner) == 1 && Fixture.Actions.Contains("inspect " + winner)
                    && Fixture.Actions.All(a => a.EndsWith(" " + winner)), "duplicate click or action on the wrong tab");
                Check(Fixture.Tabs.Select(t => t.Id).SequenceEqual(tabsBefore), "changed the browser tabs");
            }
            foreach (var available in new List<DevToolsTarget>[] { [portal], [portal, local, foreign] }) {
                Fixture.Tabs = available.ToList();
                foreach (bool incoming in new[] {true, false}) {
                    Fixture.Actions.Clear();
                    Fixture.ExpectedIncoming = incoming;
                    bool noUserTab = false;
                    try { await controller.OpenEducationDataApprovalAsync(incoming, deadline.Token); }
                    catch (InvalidOperationException e) { noUserTab = e.Message.Contains("교데통") && e.Message.Contains("탭"); }
                    Check(noUserTab && Fixture.Actions.Count == 0 && Fixture.Tabs.SequenceEqual(available),
                        "missing user tab must prompt for retry without touching the portal or monitor");
                }
            }

            Fixture.Tabs = [portal, local, foreign, service, service with { Id = "other-region", Url = "https://cne.edmgr.kr/" }];
            await CheckChoice("user", true, "incoming request did not reuse the user tab");
            await CheckChoice("user", false, "outgoing result did not reuse the same user tab");
            Fixture.Tabs.Add(service with { Id = "secondary" });
            Fixture.Inspection["user"] = new("account1", true, false);
            Fixture.Inspection["secondary"] = new("account1", true, true);
            await CheckChoice("secondary", false, "focused visible tab should win");
            Fixture.Inspection["user"] = new("account1", false, false);
            Fixture.Inspection["secondary"] = new("account1", true, false);
            await CheckChoice("secondary", true, "visible tab should win");
            Fixture.Inspection["user"] = new("account1", true, false);
            await CheckChoice("user", true, "equally visible tabs should use existing order");
            Fixture.Inspection["user"] = new("account1", false, false);
            Fixture.Inspection["secondary"] = new("account1", false, false);
            await CheckChoice("user", true, "hidden tabs must select the first user tab for a request");
            await CheckChoice("user", false, "hidden tabs must select the same user tab for a result");
            foreach (var scope in new[] {"account2", ""}) {
                Fixture.Actions.Clear();
                Fixture.ExpectedIncoming = true;
                Fixture.Inspection["secondary"] = new(scope, true, true);
                bool rejected = false;
                try { await controller.OpenEducationDataApprovalAsync(true, deadline.Token); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected && Fixture.Actions.Count == 0, "mixed or unknown account must stop before activation");
            }
            Fixture.Tabs = [service];
            foreach (var failAt in new[] { 1, 2 }) {
                Fixture.Actions.Clear();
                Fixture.ExpectedIncoming = true;
                Fixture.FailConfirmationAt = failAt;
                bool failed = false;
                try { await controller.OpenEducationDataApprovalAsync(true, deadline.Token); }
                catch (BrowserForegroundException) { failed = true; }
                Check(failed && Fixture.Actions.Count(a => a == "open user") == failAt - 1,
                    "missing native foreground confirmation must prevent a successful navigation");
            }
            Fixture.FailConfirmationAt = 0;
            foreach (var office in EducationOfficeCatalog.All) {
                Fixture.Office = office;
                controller = new PortalWorkflowController(office.Code);
                var foreignCode = office.Code == "jbe" ? "gbe" : "jbe";
                Fixture.Tabs = [
                    portal with { Id = "regional-portal", Url = office.PortalUri.AbsoluteUri },
                    service with { Id = "other-region", Url = $"https://{foreignCode}.edmgr.kr/taskPotlMain" },
                    service with { Id = "unlisted", Url = "https://unlisted.edmgr.kr/taskPotlMain" },
                    service with { Id = "foreign-monitor", Url = $"https://{office.Code}.edmgr.kr/taskPotlMain" },
                ];
                Fixture.Actions.Clear();
                bool missing = false;
                try { await controller.OpenEducationDataApprovalAsync(true, deadline.Token); }
                catch (InvalidOperationException error) { missing = error.Message.Contains(office.Name); }
                Check(missing && Fixture.Actions.Count == 0, office.Code + " must not act on a foreign or helper tab");
                Fixture.Tabs.Add(service with { Id = "regional-user", Url = $"https://{office.Code}.edmgr.kr/taskPotlMain" });
                await CheckChoice("regional-user", true, office.Code + " did not open the incoming list in the existing tab");
                await CheckChoice("regional-user", false, office.Code + " did not open the outgoing list in the existing tab");
            }
            Console.WriteLine("target checks passed");
        } finally { EducationDataMonitorTabs.Remove(1, local.Id); }
    }
}

internal enum PortalTaskKind { EducationDataIncoming, EducationDataOutgoing }
internal static class AppPreferences {
    public static string Selected = "gbe";
    public static string GetEducationOfficeCode() => Selected;
}
internal sealed class RowRouting
{
    public Func<PortalTaskKind,Task<bool>> Run = _ => throw new Exception("no route configured");
    public string? LastNotice;
    public string Connected = "gbe";
    private string _connectedEducationOfficeCode => Connected;
    public Task<bool> Open(PortalNotification entry) => OpenEducationDataNotificationAsync(entry);
    private Task<bool> RunWorkflowAsync(PortalTaskKind task) => Run(task);
    private bool _workflowRunning => false;
    private bool IsBrowserConnected() => true;
    private void ShowSessionNotice(string title, string message) => LastNotice = message;
    /* PRODUCTION_ROW_ROUTING */
}

internal static class AppLogger { public static void Info(string a, string m){} public static void Error(string a,string m,Exception e){} }
internal sealed record WorkflowResult(string Message, IntPtr ForegroundWindow = default, bool KeepActivatedBrowser = false);
internal sealed class PortalSessionExpiredException(string system, string message) : InvalidOperationException(message);
internal sealed class BrowserForegroundException(string message, Exception? innerException = null) : InvalidOperationException(message, innerException);
internal sealed record DevToolsTarget(string Id, string Type, string Title, string Url);
internal sealed partial class PortalWorkflowController(string office)
{
    private readonly EducationOffice _educationOffice = EducationOfficeCatalog.GetByCode(office);
    private readonly int _devToolsPort = 1;
    private readonly Action<string> _reportProgress = _ => {};
    /* PRODUCTION_PRESENTATION */
}
internal static class Fixture {
    public static EducationOffice Office = EducationOfficeCatalog.GetByCode("jbe");
    public static List<DevToolsTarget> Tabs = [];
    public static List<string> Actions = [];
    public static bool ExpectedIncoming;
    public static int FailConfirmationAt;
    public sealed record TabInfo(string scope, bool visible, bool focused);
    public static Dictionary<string, TabInfo> Inspection = new();
}
internal static class DevToolsDiscovery {
    public static Task<List<DevToolsTarget>> GetTargetsAsync(int port,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Fixture.Tabs.ToList());
    }
}
internal sealed class DevToolsSession(string id): IAsyncDisposable {
    public static Task<DevToolsSession> ConnectAsync(int port,string id,CancellationToken token) {
        token.ThrowIfCancellationRequested(); return Task.FromResult(new DevToolsSession(id));
    }
    public static Task<string> CreateTargetAsync(int port,Uri uri,CancellationToken token,bool background) => throw new Exception("unexpected target creation");
    public static Task CloseTargetAsync(int port,string id,CancellationToken token) => throw new Exception("unexpected target closure");
    public Task ResumeBackgroundPageAsync(CancellationToken token) => Task.CompletedTask;
    public Task ActivateTargetAsync(CancellationToken token) { Fixture.Actions.Add("activate " + id); return Task.CompletedTask; }
    public Task MaximizeTargetWindowAsync(CancellationToken token) { Fixture.Actions.Add("maximize " + id); return Task.CompletedTask; }
    public Task BringToFrontAsync(CancellationToken token) { Fixture.Actions.Add("foreground " + id); return Task.CompletedTask; }
    public IntPtr PresentedWindowHandle { get; private set; }
    public Task ConfirmForegroundWindowAsync(CancellationToken token) {
        Fixture.Actions.Add("confirmed " + id);
        if (Fixture.FailConfirmationAt > 0 && Fixture.Actions.Count(a => a == "confirmed " + id) == Fixture.FailConfirmationAt)
            throw new BrowserForegroundException("foreground unavailable");
        PresentedWindowHandle = new IntPtr(721);
        return Task.CompletedTask;
    }
    public Task<JsonElement> EvaluateAsync(string expression,bool userGesture=false,CancellationToken cancellationToken=default) {
        if (!userGesture && expression == PortalWorkflowController.EducationDataTabInspectionScript(Fixture.Office))
            return Task.FromResult(JsonSerializer.SerializeToElement(Fixture.Inspection[id]));
        Probe.Check(expression == PortalWorkflowController.EducationDataApprovalNavigationScript(Fixture.Office, Fixture.ExpectedIncoming, userGesture), "wrong service navigation");
        Fixture.Actions.Add((userGesture ? "open " : "inspect ") + id);
        return Task.FromResult(JsonSerializer.SerializeToElement(userGesture ? "opened" : "selected"));
    }
    public Task<string?> EvaluateStringAsync(string expression,CancellationToken cancellationToken=default) {
        Fixture.Actions.Add("inspect portal menu " + id);
        return Task.FromResult<string?>("button");
    }
    public Task<bool> EvaluateBooleanAsync(string expression,bool userGesture=false,CancellationToken cancellationToken=default) {
        if (id == "portal") {
            Probe.Check(userGesture && expression == PortalWorkflowController.EducationDataPortalMenuScript(Fixture.Office, true, "button"), "wrong portal action");
            Fixture.Actions.Add("launch portal");
            Fixture.Tabs.Add(new("unexpected-new-tab", "page", "교데통", "https://jbe.edmgr.kr/taskPotlMain"));
            return Task.FromResult(true);
        }
        Probe.Check(!userGesture && expression.Contains("OneClickPortal.EducationDataApprovalMonitor"), "wrong tab inspection");
        return Task.FromResult(id == "foreign-monitor");
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
`;
