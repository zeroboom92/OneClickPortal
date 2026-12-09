import test, { before, after } from 'node:test';
import assert from 'node:assert/strict';
import { spawn, execFile } from 'node:child_process';
import { createInterface } from 'node:readline';
import { mkdtemp, copyFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve, dirname, basename } from 'node:path';
import { promisify } from 'node:util';
import { webcrypto } from 'node:crypto';
import vm from 'node:vm';

const run = promisify(execFile);
let dir;
before(async () => {
  dir = await mkdtemp(join(tmpdir(), 'oneclick-education-reader-'));
  for (const file of ['EducationDataApprovalReader.cs', 'EducationOffice.cs', 'NotificationCenter.cs'])
    await copyFile(new URL('../' + file, import.meta.url), join(dir, file));
  await writeFile(join(dir, 'Probe.csproj'), '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>');
  await writeFile(join(dir, 'Program.cs'), probe);
  await run('dotnet', ['build', join(dir, 'Probe.csproj'), '-c', 'Release', '--nologo'], { timeout: 80_000 })
    .catch(error => { throw new Error([error.message, error.stdout, error.stderr].join('\n')); });
});
after(async () => {
  if (!dir) return;
  assert.equal(dirname(resolve(dir)), resolve(tmpdir()));
  assert.ok(basename(dir).startsWith('oneclick-education-reader-'));
  await rm(dir, { recursive: true, force: true });
});

const row = (id, status = '대기') => ({ dmndId: id, aprvPrgrsSttsNm: status });
const origin = 'https://jbe.edmgr.kr';

function portal() {
  let scenario, incoming, page, previousPage, filter, user, handlers, visits, mounted = false;
  const savedPages = { received: 1, sent: 1 };
  const defaultStates = 'mock-pending,mock-approved';
  let selectedStates = defaultStates;
  const actions = [];
  const name = () => incoming ? 'received' : 'sent';
  const view = () => (incoming ? scenario.received : scenario.sent) ?? {};
  const records = () => {
    if (view().firstEmpty && visits[name()] === 1) return [];
    const rows = view().rows ?? [];
    return incoming || !selectedStates ? rows : rows.filter(row => ['대기', '승인완료'].includes(row.aprvPrgrsSttsNm));
  };
  const total = () => view().changedTotal && page === 2 ? records().length + 1 : records().length;
  const perPage = 2;
  const sub = {
    status: 'IDLE', xhr: { status: 200 }, isSuccess: () => !view().failure,
    addEventListener: (name, callback) => handlers.set(name, callback),
    removeEventListener: (name, callback) => { if (handlers.get(name) === callback) handlers.delete(name); },
  };
  function submit(next) {
    page = next;
    savedPages[name()] = page;
    actions.push([incoming ? 'received' : 'sent', 'query', page, filter]);
    if (view().switchAccount === next) user = 'changed-account';
    sub.xhr = { status: view().httpError ? 500 : 200 };
    queueMicrotask(() => {
      if (view().overlapped) sub.xhr = { status: 200 };
      handlers.get(view().failure ? 'submit-error' : 'submit-success')?.();
      handlers.get('submit-done')?.();
    });
  }
  const data = {
    id: 'dsInerAprv', getColumnNames: () => ['dmndId', 'aprvPrgrsSttsNm'],
    getRowCount: () => records().slice((page - 1) * perPage, page * perPage).length,
    getValue: (i, key) => records()[(page - 1) * perPage + i][key],
  };
  const index = {
    type: 'pageindexer', get currentPageIndex() { return page; },
    set currentPageIndex(next) { previousPage = page; page = next; }, get lastPageIndex() { return Math.ceil(total() / perPage); },
    get totalRowCount() { return view().badPager ? total() + 1 : total(); },
    dispatchEvent(e) {
      if (e.type !== 'selection-change' || e.oldSelection?.[0] !== previousPage || e.newSelection?.[0] !== page)
        throw Error('unexpected page event');
      actions.push([name(), 'navigate', previousPage, page]);
      submit(page);
    },
  };
  const filterControl = {
    getItemByValue: value => ({ label: value === 'W' && !view().wrongFilter ? '대기' : '다른 상태' }),
    get value() { return filter; },
    selectItemByValue(value) { filter = value; actions.push(['filter', value]); },
  };
  const controls = {
    // The portal search button refreshes the selected page. It does not return to page one.
    grdMain: { dataSet: data }, subMain: sub, btnSearch: { text: '조회', click: () => submit(page) },
    dmSearch: { getValue(key) {
      if (key === 'aprvPrcsSeCd') return filter;
      if (!incoming && key === 'aprvPrgrsSttsCd') return view().staleBinding ? defaultStates : selectedStates;
      return key === 'dmndTtl' && view().restricted ? 'filtered' : '';
    } },
    searchAprvPrcsSeCd: filterControl,
    searchAprvPrgrsSttsCd: {
      type: 'checkboxgroup', get value() { return selectedStates; },
      set value(next) { actions.push(['sent', 'states', selectedStates, next]); selectedStates = next; },
    },
    dmPageInfo: { getValue: key => ({ recordsTotal: total(), recordCountPerPage: perPage, pageNo: page })[key] },
    pageIndexer: { getEmbeddedAppInstance: () => ({ lookup: key => key === 'pageIndex' ? index : undefined }) },
  };
  const root = {
    app: { id: 'in/main/in_cof_cofmn01_m01' },
    lookup: key => key === 'dmSession' ? { getValue: field => field === 'userId' ? user : 'school-one' } : undefined,
  };
  const app = {
    app: { get id() { return 'in/myw/myw/mb/in_myw_mywmb01_' + (incoming ? 'm02' : 'm01'); } },
    lookup: key => controls[key],
  };
  const element = (text, click) => ({ innerText: text,
    getBoundingClientRect: () => ({ width: 150, height: 25 }),
    getAttribute: () => null, closest: () => null, matches: () => !!click, click });
  const open = value => {
    incoming = value; mounted = true; page = savedPages[name()]; filter = 'R'; user = view().account ?? 'user-one';
    if (!incoming) selectedStates = defaultStates;
    visits[name()]++;
    actions.push(['open', value ? 'received' : 'sent']);
  };
  const box = Object.assign(element(''), { querySelectorAll: () => [
    element('내부승인('), element('요청 0', () => open(false)), element('처리 2', () => open(true)), element(')'),
  ] });
  const document = { visibilityState: 'hidden', hasFocus: () => false,
    querySelectorAll(selector) {
      if (selector === '.status-box') return [box];
      return [];
    } };
  class CSelectionEvent { constructor(type, data) { this.type = type; Object.assign(this, data); } }
  const context = vm.createContext({ crypto: webcrypto, TextEncoder, setTimeout, clearTimeout,
    location: new URL(origin + '/taskPotlMain'), document, getComputedStyle: () => ({ visibility: 'visible' }),
    cpr: { core: { Platform: { INSTANCE: { getAllRunningAppInstances: () => mounted ? { root, app } : { root } } } }, events: { CSelectionEvent } } });
  return {
    actions, reset(next) {
      scenario = next;
      if (!mounted) { incoming = true; page = savedPages.received; filter = 'R'; }
      user = view().account ?? 'user-one';
      handlers = new Map(); visits = { received: 0, sent: 0 };
    },
    evaluate: expression => vm.runInContext(expression, context),
  };
}

// The production C# reader sends its actual generated scripts here. Only browser transport and
// site controls are synthetic; parsing, pagination, hashing and observation run end to end.
async function observe(scenarios) {
  const site = portal(), observations = [];
  const process = spawn('dotnet', [join(dir, 'bin/Release/net8.0/Probe.dll'), String(scenarios.length),
    join(dir, 'history-' + webcrypto.randomUUID() + '.json')], { stdio: 'pipe', windowsHide: true });
  let stderr = '';
  process.stderr.on('data', chunk => { stderr += chunk; });
  const done = new Promise((resolve, reject) => { process.on('error', reject); process.on('close', resolve); });
  const timeout = setTimeout(() => process.kill(), 35_000);
  try {
    for await (const line of createInterface({ input: process.stdout, crlfDelay: Infinity })) {
      const msg = JSON.parse(line);
      if ('poll' in msg) {
        site.actions.push(['poll', msg.poll]);
        site.reset(scenarios[msg.poll]);
      }
      else if (msg.script) process.stdin.write(JSON.stringify(await site.evaluate(msg.script)) + '\n');
      else observations.push(msg);
    }
    assert.equal(await done, 0, stderr);
    assert.equal(stderr, '', 'unexpected reader diagnostics');
    return { observations, actions: site.actions };
  } finally {
    clearTimeout(timeout);
    if (process.exitCode === null && !process.killed) process.kill();
  }
}

test('real approval page scripts and C# pagination detect a new request and a changed result moved to page two', async () => {
  const initial = { received: { rows: [row('in-a'), row('in-b'), row('in-c')] },
    sent: { firstEmpty: true, rows: [row('out-a'), row('out-b', '승인완료'), row('out-c', '회수')] } };
  const later = { received: { rows: [row('in-c'), row('in-b'), row('in-new')] },
    sent: { rows: [row('out-c', '회수'), row('out-b', '승인완료'), row('out-a', '승인완료')] } };
  const recalledAndReturned = { ...later,
    sent: { rows: [row('out-c', '회수'), row('out-b', '반려완료'), row('out-a', '회수')] } };
  const { observations: [first, second, stable, last, emptied], actions } = await observe([initial, later, later, recalledAndReturned, {}]);
  assert.equal(first.result.Requests?.length, 3, JSON.stringify({ first, actions }));
  assert.deepEqual(first.result.Results.map(row => row.Status), ['대기', '승인', '회수']);
  assert.deepEqual(first.alerts, []);
  assert.deepEqual(second.alerts.sort(), ['EducationDataRequest', 'EducationDataResult']);
  assert.deepEqual(stable.alerts, []);
  assert.deepEqual(last.result.Results.map(row => row.Status), ['회수', '반려', '회수']);
  assert.deepEqual(last.alerts, ['EducationDataResult']);
  assert.deepEqual(last.counts, [2]);
  assert.deepEqual([emptied.result.Requests, emptied.result.Results, emptied.alerts], [[], [], []],
    'a previous page two can become an empty first page in the following poll');
  assert.ok(actions.some(([view, op, page, filter]) => view === 'received' && op === 'query' && page === 2 && filter === 'W'));
  assert.ok(actions.some(([view, op, page]) => view === 'sent' && op === 'query' && page === 2));
  const start = actions.findIndex(([kind, value]) => kind === 'poll' && value === 1);
  const end = actions.findIndex(([kind, value]) => kind === 'poll' && value === 2);
  const secondPass = actions.slice(start + 1, end);
  assert.ok(secondPass.some(([view, op, old, next]) =>
    view === 'sent' && op === 'states' && old === 'mock-pending,mock-approved' && next === ''),
    'clear the observed two-option default before reading withdrawn and rejected results');
  assert.deepEqual(secondPass.filter(([view, op]) => view === 'sent' && op === 'navigate').map(action => action.slice(2)),
    [[2, 1], [1, 2]], 'a full second poll has to return to page one and walk forward again');
  assert.doesNotMatch(JSON.stringify(second.result), /out-a|in-new|user-one|school-one/);
});

test('successful empty views, filter and transport failures, duplicate IDs, and changed account or totals are distinct', async () => {
  const triple = [row('1'), row('2'), row('3', '반려')];
  const { observations } = await observe([
    {}, { received: { wrongFilter: true } }, { sent: { failure: true } }, { received: { httpError: true } },
    { sent: { rows: [row('a'), row('b'), row('a')] } }, { sent: { rows: triple, changedTotal: true } },
    { sent: { rows: triple, switchAccount: 2 } }, { sent: { account: 'different-person' } },
    { sent: { rows: [row('invalid-status', 'UNKNOWN')] } }, { received: { restricted: true } },
    { sent: { badPager: true } }, { sent: { staleBinding: true } }, { sent: { overlapped: true } },
  ]);
  const results = observations.map(x => x.result);
  assert.deepEqual([results[0].Requests, results[0].Results], [[], []]);
  assert.equal(results[1].Requests, null); assert.deepEqual(results[1].Results, []);
  assert.deepEqual(results[2].Requests, []); assert.equal(results[2].Results, null);
  assert.equal(results[3].Requests, null);
  assert.equal(results[9].Requests, null);
  for (const i of [4, 5, 6, 8, 10, 11, 12]) assert.equal(results[i].Results, null, 'malformed result view ' + i);
  assert.deepEqual([results[7].Scope, results[7].Requests, results[7].Results], [null, null, null]);
  assert.ok(observations.every(observation => observation.alerts.length === 0));
});

const probe = String.raw`
using System.Text.Json;
using BrowserThumbnailPrototype;
Console.InputEncoding = new System.Text.UTF8Encoding(false);
Console.OutputEncoding = new System.Text.UTF8Encoding(false);
var reader = new EducationDataApprovalReader();
var center = new NotificationCenter(args[1]);
for (int poll = 0; poll < int.Parse(args[0]); poll++) {
    Console.WriteLine(JsonSerializer.Serialize(new { poll }));
    var result = await reader.ReadAsync(9222, EducationOfficeCatalog.Default, CancellationToken.None);
    var added = result.Scope is null ? Array.Empty<PortalNotification>()
        : center.ObserveEducationDataApprovals(result.Scope, result.Requests, result.Results);
    Console.WriteLine(JsonSerializer.Serialize(new { result, alerts = added.Select(entry => entry.Kind.ToString()),
        counts = added.Select(entry => entry.ItemCount) }));
}
namespace BrowserThumbnailPrototype {
    internal static class AppLogger { public static void Info(string area, string message) => Console.Error.WriteLine(message); }
    internal sealed record DevToolsTarget(string Id, string Type, string Title, string Url);
    internal static class EducationDataMonitorTabs {
        internal static bool Contains(int port, string id) => id == "monitor";
        internal static void Add(int port, string id) {}
        internal static void Remove(int port, string id) {}
    }
    internal static class DevToolsDiscovery {
        internal static Task<List<DevToolsTarget>> GetTargetsAsync(int port, CancellationToken token) =>
            Task.FromResult<List<DevToolsTarget>>([new("user","page","service","https://jbe.edmgr.kr/taskPotlMain"),
                new("monitor","page","monitor","https://jbe.edmgr.kr/taskPotlMain")]);
    }
    internal sealed class DevToolsSession : IAsyncDisposable {
        public static Task<string> CreateTargetAsync(int port, Uri uri, CancellationToken token, bool background) =>
            background ? Task.FromResult("monitor") : throw new Exception("foreground page opened");
        public static Task CloseTargetAsync(int port, string id, CancellationToken token) => Task.CompletedTask;
        public static Task<DevToolsSession> ConnectAsync(int port, string id, CancellationToken token) =>
            id == "monitor" ? Task.FromResult(new DevToolsSession()) : throw new Exception("working page changed");
        public Task ResumeBackgroundPageAsync(CancellationToken token) => Task.CompletedTask;
        public Task<string?> EvaluateStringAsync(string script, CancellationToken token) => Task.FromResult<string?>("owned");
        public Task<JsonElement> EvaluateAsync(string script, bool userGesture = false, CancellationToken cancellationToken = default) {
            Console.WriteLine(JsonSerializer.Serialize(new { script }));
            using var reply = JsonDocument.Parse(Console.ReadLine() ?? throw new EndOfStreamException());
            return Task.FromResult(reply.RootElement.Clone());
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
`;
