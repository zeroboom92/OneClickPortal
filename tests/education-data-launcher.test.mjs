import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { copyFile, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import test, { after, before } from 'node:test';
import { promisify } from 'node:util';
import vm from 'node:vm';

const sourceFile = new URL('../PortalWorkflowController.EducationData.cs', import.meta.url);
const portalOrigin = 'https://jbe.eduptl.kr';
const service = '교육행정데이터통합관리';
const serviceHost = 'jbe.edmgr.kr';
let dir, assembly, scripts;
const run = promisify(execFile);

before(async () => {
  dir = await mkdtemp(join(tmpdir(), 'oneclick-education-data-launcher-'));
  await Promise.all([
    copyFile(sourceFile, join(dir, 'EducationData.cs')),
    copyFile(new URL('../EducationOffice.cs', import.meta.url), join(dir, 'EducationOffice.cs')),
    writeFile(join(dir, 'Program.cs'), probe),
    writeFile(join(dir, 'Probe.csproj'), '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>'),
  ]);
  await run('dotnet', ['build', join(dir, 'Probe.csproj'), '--configuration', 'Release', '--nologo'],
    { timeout: 80_000 }).catch(error => { throw new Error([error.message, error.stdout, error.stderr].join('\n')); });
  assembly = join(dir, 'bin', 'Release', 'net8.0', 'Probe.dll');
  scripts = JSON.parse((await run('dotnet', [assembly, 'scripts'])).stdout);
});
after(async () => {
  if (!dir) return;
  assert.equal(dirname(resolve(dir)), resolve(tmpdir()));
  assert.ok(basename(dir).startsWith('oneclick-education-data-launcher-'));
  await rm(dir, { recursive: true, force: true });
});

function menuFixture(controls = [], frames = [], origin = portalOrigin) {
  const document = {
    baseURI: origin + '/',
    defaultView: { getComputedStyle: el => ({ display: 'block', visibility: 'visible', ...el.style }) },
    querySelectorAll: selector => selector === 'iframe,frame' ? frames : controls,
  };
  for (const node of [...controls, ...frames]) node.ownerDocument = document;
  return document;
}

function control(label, { href, target, hidden, disabled, style, parentLink, frame } = {}) {
  const attributes = new Map(Object.entries({ href, target }).filter(([, value]) => value !== undefined));
  return {
    innerText: label, disabled, style, clicks: [], parentElement: parentLink, ...frame,
    getBoundingClientRect: () => ({ width: 100, height: 24 }),
    contains(node) {
      for (let ancestor = node; ancestor; ancestor = ancestor.parentElement) {
        if (ancestor === this) return true;
      }
      return false;
    },
    closest(selector) {
      if (selector === 'a[href]') return parentLink ?? (href ? this : null);
      return hidden ? this : null;
    },
    querySelector: () => null,
    getAttribute: name => attributes.get(name) ?? null,
    setAttribute: (name, value) => attributes.set(name, value),
    removeAttribute: name => attributes.delete(name),
    set target(value) { attributes.set('target', value); },
    click() { this.clicks.push(attributes.get('target') ?? null); },
  };
}

function evaluateMenu(document, click = false, expectedHost, code = 'jbe') {
  const operation = !click ? 'inspect' : expectedHost ? 'clickHost' : 'clickButton';
  return vm.runInNewContext(scripts[code][operation], { location: new URL(document.baseURI), document, URL });
}

test('observes the portal menu without clicking and preserves the portal when a plain service link opens', () => {
  for (const [initialTarget, label] of [
    [undefined, '교육행정 데이터통합관리 (새창열림)'],
    ['_self', '교데통(교육행정데이터통합관리)'],
    ['_blank', '교육행정데이터통합관리(교데통) (새창열기)'],
  ]) {
    const link = control(label, { href: 'https://' + serviceHost, target: initialTarget });
    const doc = menuFixture([control('나이스'), link, control('교데통 내부승인 처리')]);
    assert.equal(evaluateMenu(doc), serviceHost);
    assert.deepEqual(link.clicks, []);
    assert.equal(evaluateMenu(doc, true, serviceHost), true);
    assert.deepEqual(link.clicks, ['_blank']);
    assert.equal(link.getAttribute('target'), initialTarget ?? null);
  }
});

test('one menu can have both a link and a matching child, and a portal redirect retains its original target', () => {
  const link = control(service, { href: '/go/data' });
  const child = control(service, { parentLink: link });
  const doc = menuFixture([link, child]);
  assert.equal(evaluateMenu(doc), 'button');
  assert.equal(evaluateMenu(doc, true, serviceHost), false, 'menu identity changed before the click');
  assert.equal(evaluateMenu(doc, true), true);
  assert.deepEqual(link.clicks, ['_blank']);
  assert.deepEqual(child.clicks, []);
  assert.equal(link.getAttribute('target'), null);
});

test('each office opens its own service link and leaves other regional or unlisted links alone', () => {
  for (const code of Object.keys(scripts)) {
    const officePortal = 'https://' + code + '.eduptl.kr';
    const host = code + '.edmgr.kr';
    const own = control(service, { href: 'https://' + host + '/taskPotlMain' });
    const otherCode = code === 'gbe' ? 'jbe' : 'gbe';
    const other = control(service, { href: 'https://' + otherCode + '.edmgr.kr/taskPotlMain' });
    const unlisted = control(service, { href: 'https://unknown.edmgr.kr/taskPotlMain' });
    const doc = menuFixture([other, own, unlisted], [], officePortal);
    assert.equal(evaluateMenu(doc, false, undefined, code), host);
    assert.equal(evaluateMenu(doc, true, host, code), true);
    assert.deepEqual(own.clicks, ['_blank']);
    assert.deepEqual(other.clicks, []);
    assert.deepEqual(unlisted.clicks, []);
    assert.equal(Boolean(evaluateMenu(doc, true, host, otherCode)), false);
  }
});

test('recognizes the education data portal label while preserving the regional HTTPS restriction', () => {
  const portal = 'https://goe.eduptl.kr';
  const regionLink = control('교육데이터포털 (새창열림)', { href: 'https://goe.edmgr.kr/main' });
  const publicLink = control('교육데이터포털', { href: 'https://www.edmgr.kr/' });
  const doc = menuFixture([regionLink, publicLink], [], portal);
  assert.equal(evaluateMenu(doc, false, undefined, 'goe'), 'goe.edmgr.kr');
  assert.equal(evaluateMenu(doc, true, 'goe.edmgr.kr', 'goe'), true);
  assert.deepEqual(regionLink.clicks, ['_blank']);
  assert.deepEqual(publicLink.clicks, []);
  const redirect = control('교육데이터포털', { href: '/go/data' });
  assert.equal(evaluateMenu(menuFixture([redirect], [], portal), true, undefined, 'goe'), true);
});

test('opens an unambiguous service button in a visible same-origin portal frame', () => {
  const button = control('교데통');
  const other = control(service);
  const frame = (doc, origin) => control('', { frame: { contentDocument: doc, contentWindow: { location: { origin } } } });
  const doc = menuFixture([], [
    frame(menuFixture([other]), 'https://other.invalid'),
    frame(menuFixture([button]), portalOrigin),
  ]);
  assert.equal(evaluateMenu(doc), 'button');
  assert.equal(evaluateMenu(doc, true), true);
  assert.equal(button.clicks.length, 1);
  assert.equal(other.clicks.length, 0);
});

test('missing, hidden, disabled, duplicate or misleading portal controls are left alone', () => {
  const groups = [
    [], [control('교데통 공지사항')], [control('요청'), control('처리')],
    [control(service, { hidden: true })], [control(service, { disabled: true })],
    [control(service, { style: { visibility: 'hidden' } })],
    [control(service), control('교데통')],
    ...['https://other.invalid', 'https://cne.edmgr.kr', 'https://jbe.edmgr.kr.example.test', 'https://user@jbe.edmgr.kr',
      'http://jbe.edmgr.kr', 'https://jbe.edmgr.kr:9443', 'blob:https://jbe.edmgr.kr/example'].map(href => [control(service, { href })]),
  ];
  for (const group of groups) {
    const doc = menuFixture(group);
    assert.equal(Boolean(evaluateMenu(doc, true)), false);
    assert.ok(group.every(node => node.clicks.length === 0));
  }
  const button = control('교데통');
  for (const origin of ['https://other.invalid', 'https://user@jbe.eduptl.kr'])
    assert.equal(Boolean(evaluateMenu(menuFixture([button], [], origin), true)), false);
  assert.equal(button.clicks.length, 0);
});

test('production tab preparation reuses or opens one target, limits failures and honors cancellation', async () => {
  const { stdout } = await run('dotnet', [assembly], { timeout: 30_000 })
    .catch(error => { throw new Error([error.message, error.stdout, error.stderr].join('\n')); });
  assert.match(stdout, /Education data launcher scenarios passed/);
});

test('the settings and initial browser connection honor opt-in and retain a usable connection after a missing tab', async () => {
  const main = await readFile(new URL('../MainForm.cs', import.meta.url), 'utf8');
  const settingsStart = main.indexOf('private void OpenSettings()');
  const cancel = main.indexOf('if (dialog.ShowDialog(this) != DialogResult.OK) return;', settingsStart);
  const save = main.indexOf('AppPreferences.SetEducationDataNotificationsEnabled(', settingsStart);
  assert.ok(settingsStart >= 0 && cancel > settingsStart && save > cancel);
  const nice = main.indexOf('await CheckNiceApprovalsOnConnectAsync(');
  const gate = main.indexOf('if (educationOffice.SupportsEducationDataNotifications && AppPreferences.AreEducationDataNotificationsEnabled(educationOffice.Code))', nice);
  const prepare = main.indexOf('!await controller.TryPrepareEducationDataAsync(', gate);
  const connected = main.indexOf('SetConnectionStatus($"{selected.DisplayName} 연결됨")', prepare);
  assert.ok(nice >= 0 && gate > nice && prepare > gate && connected > prepare);
  assert.match(main.slice(prepare, connected), /UpdateAutoRefreshTimer\(\)/);
  assert.doesNotMatch(main.slice(prepare, connected), /throw |return;|DisconnectBrowser\(|ResetFailedBrowserConnection\(/);
});

const probe = String.raw`
using BrowserThumbnailPrototype;

if (args.Length == 1 && args[0] == "scripts") {
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(EducationOfficeCatalog.All.ToDictionary(office => office.Code, office => new {
        inspect = PortalWorkflowController.EducationDataPortalMenuScript(office, false),
        clickButton = PortalWorkflowController.EducationDataPortalMenuScript(office, true, "button"),
        clickHost = PortalWorkflowController.EducationDataPortalMenuScript(office, true, new Uri(office.EducationDataOrigin).Host)
    })));
    return;
}
var portal = new DevToolsTarget("portal", "page", "업무포털", "https://jbe.eduptl.kr/main");
var data = new DevToolsTarget("data", "page", "교육행정데이터통합관리", "https://jbe.edmgr.kr/main");
var controller = new PortalWorkflowController("jbe");
void Check(bool condition, string name) { if (!condition) throw new Exception(name); }
async Task<bool> Prepare() => await controller.TryPrepareEducationDataAsync(CancellationToken.None);

Fixture.Reset(portal);
Check(!await new PortalWorkflowController("gbe").TryPrepareEducationDataAsync(CancellationToken.None)
    && Fixture.Connections == 0 && Fixture.Clicks == 0, "a different education office's portal cannot be used");
Fixture.Reset(portal, data);
Check(await Prepare() && Fixture.Connections == 0 && Fixture.Clicks == 0, "already open");

Fixture.Reset(portal, data with { Title = "승인처리" });
Check(await Prepare() && Fixture.Connections == 0, "reuse known service host during login and navigation");
Fixture.Reset(portal, data with { Title = "승인처리", Url = "https://office-test.edmgr.kr/work" });
Fixture.OnClick = () => Fixture.Targets.Add(data);
Check(await Prepare() && Fixture.Connections == 1 && Fixture.Clicks == 1, "unlisted service tab does not replace the correct regional tab");

foreach (var office in EducationOfficeCatalog.All) {
    var matching = data with { Url = office.EducationDataOrigin + "/taskPotlMain" };
    var other = office.Code == "jbe" ? "gbe" : "jbe";
    var regional = new PortalWorkflowController(office.Code);
    Fixture.Reset(portal with { Url = office.PortalUri.AbsoluteUri }, data with { Id = "other", Url = $"https://{other}.edmgr.kr/taskPotlMain" });
    Fixture.OnClick = () => Fixture.Targets.Add(matching);
    Check(await regional.TryPrepareEducationDataAsync(CancellationToken.None)
        && await regional.TryPrepareEducationDataAsync(CancellationToken.None) && Fixture.Clicks == 1,
        $"prepare and reuse the tab for {office.Code}");
}

Fixture.Reset(portal, data with { Url = "https://cne.edmgr.kr/" },
    data with { Url = "https://jbe.edmgr.kr.example.test/" }, data with { Type = "iframe" });
Fixture.OnClick = () => Fixture.Targets.Add(data);
Check(await Prepare() && await Prepare() && Fixture.Clicks == 1, "opened once, reused on next connect");

Fixture.Reset(portal);
Fixture.Menu = "";
Check(!await Prepare() && Fixture.Clicks == 0, "absent menu");
Fixture.Reset(portal, portal with { Id = "other-portal" });
Check(!await Prepare() && Fixture.Connections == 0, "ambiguous portal");
Fixture.Reset(portal with { Url = "https://jbe.eduptl.kr.example.test/" });
Check(!await Prepare() && Fixture.Connections == 0, "wrong portal");

Fixture.Reset(portal);
Fixture.OnClick = () => throw new InvalidOperationException("page detached");
Check(!await Prepare() && Fixture.Clicks == 1, "optional connection error");
Fixture.Reset(portal);
Check(!await Prepare() && Fixture.Clicks == 1, "blocked popup never causes a second click");

Fixture.Reset(portal);
using var cancel = new CancellationTokenSource();
Fixture.OnClick = cancel.Cancel;
try {
    await controller.TryPrepareEducationDataAsync(cancel.Token);
    throw new Exception("expected cancellation");
} catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
Check(Fixture.Clicks == 1, "cancelled wait");
Console.WriteLine("Education data launcher scenarios passed");

namespace BrowserThumbnailPrototype
{
    internal sealed partial class PortalWorkflowController(string office)
    {
        private readonly EducationOffice _educationOffice = EducationOfficeCatalog.GetByCode(office);
        private readonly int _devToolsPort = 1;
    }
    internal sealed record DevToolsTarget(string Id, string Type, string Title, string Url);
    internal static class Fixture
    {
        internal static List<DevToolsTarget> Targets = [];
        internal static string Menu = "";
        internal static Action? OnClick;
        internal static int Connections, Clicks, Reads;
        internal static void Reset(params DevToolsTarget[] targets)
        {
            Targets = [.. targets];
            Menu = "button"; OnClick = null; Connections = Clicks = Reads = 0;
        }
    }
    internal static class DevToolsDiscovery
    {
        public static Task<List<DevToolsTarget>> GetTargetsAsync(int port, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Fixture.Reads++;
            return Task.FromResult(Fixture.Targets.ToList());
        }
    }
    internal sealed class DevToolsSession : IAsyncDisposable
    {
        public static Task<DevToolsSession> ConnectAsync(int port, string id, CancellationToken token)
        {
            if (id != "portal") throw new InvalidOperationException("Unexpected browser target");
            Fixture.Connections++;
            return Task.FromResult(new DevToolsSession());
        }
        public Task<string?> EvaluateStringAsync(string script, CancellationToken token) =>
            Task.FromResult<string?>(Fixture.Menu);
        public Task<bool> EvaluateBooleanAsync(string script, bool userGesture, CancellationToken token)
        {
            if (!userGesture) throw new InvalidOperationException("Missing popup gesture");
            Fixture.Clicks++; Fixture.OnClick?.Invoke();
            return Task.FromResult(true);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    internal static class AppLogger { public static void Info(string category, string message) { } }
}
`;
