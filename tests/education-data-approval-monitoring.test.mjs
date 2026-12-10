import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { basename, dirname, join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { execFile } from 'node:child_process';

const run = promisify(execFile);
const root = fileURLToPath(new URL('../', import.meta.url));
const xml = value => value.replaceAll('&', '&amp;').replaceAll('"', '&quot;');

test('saved education data preferences, manual refresh, timer ticks and disconnects reach the monitor', async () => {
  const main = await readFile(join(root, 'MainForm.cs'), 'utf8');
  assert.match(main, /\.Tick \+= [^;]*RefreshEducationDataApprovalsAsync\(/);
  assert.match(main, /RefreshEducationDataApprovalsAsync\(force: true\)/);
  const save = main.indexOf('AppPreferences.SetEducationDataNotificationsEnabled(officeCode, enabled)');
  const update = main.indexOf('UpdateAutoRefreshTimer()', main.indexOf('private void OpenSettings()'));
  assert.ok(save >= 0 && update > save, 'saving preferences must update monitoring');
  assert.match(main, /private void UpdateAutoRefreshTimer\(\)[\s\S]*?UpdateEducationDataApprovalMonitoring\(\)/);
  for (const method of ['DisconnectBrowser', 'CheckSourceWindow']) {
    const body = main.split('private void ' + method + '()')[1].split('private void ')[0];
    assert.match(body, /StopEducationDataApprovalMonitoring\(\)/);
  }
});

test('production monitor ignores other offices and stale reads, preserves incomplete views, and resumes quietly',
  { timeout: 120_000 }, async () => {
    const directory = await mkdtemp(join(tmpdir(), 'oneclick-education-data-monitor-'));
    try {
      const sources = ['MainForm.EducationDataApprovals.cs', 'NotificationCenter.cs',
        'EducationOffice.cs', 'ApprovalPollingSchedule.cs'];
      const project = join(directory, 'Probe.csproj');
      await writeFile(project, `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>
        <TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
        </PropertyGroup><ItemGroup>${sources.map(name => `<Compile Include="${xml(resolve(root, name))}" Link="${name}" />`).join('')}
        </ItemGroup></Project>`);
      await writeFile(join(directory, 'Program.cs'), probe);
      const { stdout } = await run('dotnet', ['run', '--project', project, '--configuration', 'Release',
        '--', join(directory, 'history.json')], { timeout: 95_000 }).catch(error => {
        throw new Error([error.message, error.stdout, error.stderr].join('\n'));
      });
      assert.match(stdout, /PASS: education data monitor/);
    } finally {
      assert.equal(dirname(resolve(directory)), resolve(tmpdir()));
      assert.ok(basename(directory).startsWith('oneclick-education-data-monitor-'));
      await rm(directory, { recursive: true, force: true });
    }
  });

const probe = String.raw`
using BrowserThumbnailPrototype;

await new MainForm(args.Single()).Run();

namespace System.Windows.Forms
{
    internal sealed class Timer
    {
        public int Interval { get; set; }
        public bool Enabled { get; private set; }
        public void Start() => Enabled = true;
        public void Stop() => Enabled = false;
    }
}

namespace BrowserThumbnailPrototype
{
    internal static class AppPreferences
    {
        public static bool Enabled;
        public static string Office = "jbe";
        public static bool AreEducationDataNotificationsEnabled(string code) => code == Office && Enabled;
        public static string GetEducationOfficeCode() => Office;
    }
    internal sealed record EducationDataApprovalReadResult(
        string? Scope, IReadOnlyList<string>? Requests, IReadOnlyList<EducationDataApprovalResult>? Results, string Status);
    internal sealed class EducationDataApprovalReader
    {
        internal static int Reads;
        internal static TaskCompletionSource<EducationDataApprovalReadResult>? Pending;
        internal static Task? NextCleanup;
        internal static CancellationToken LastToken;
        internal static EducationDataApprovalReadResult Next = new("account", [], [], "정상");
        public Task<EducationDataApprovalReadResult> ReadAsync(int port, EducationOffice office, CancellationToken token)
        {
            if (port != 1234 || !office.SupportsEducationDataNotifications) throw new Exception("unexpected target");
            Reads++;
            LastToken = token;
            return Pending?.Task ?? Task.FromResult(Next);
        }
        public Task CloseAsync()
        {
            var cleanup = NextCleanup;
            NextCleanup = null;
            return cleanup ?? Task.CompletedTask;
        }
    }

    internal static class AppLogger
    {
        public static void Info(string area, string message) {}
    }

    public sealed partial class MainForm
    {
        readonly NotificationCenter _notificationCenter;
        int? _devToolsPort = 1234;
        string? _connectedEducationOfficeCode = "jbe";
        IntPtr _sourceWindow = new(1);
        long _connectionGeneration;
        bool _isClosing, _workflowRunning;
        bool _studentNotificationPreview;
        bool IsDisposed => false;
        bool Disposing => false;
        bool IsBrowserConnected() => _sourceWindow != IntPtr.Zero && _devToolsPort.HasValue;
        void RefreshNotificationSourceStatus() {}
        void ShowNewNotificationPopup(IReadOnlyList<PortalNotification> entries) {}
        public MainForm(string path) => _notificationCenter = new(path);
        static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }

        public async Task Run()
        {
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(EducationDataApprovalReader.Reads == 0, "off preference");
            AppPreferences.Enabled = true;
            AppPreferences.Office = "sen";
            UpdateEducationDataApprovalMonitoring();
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(EducationDataApprovalReader.Reads == 0, "other office");
            AppPreferences.Office = "jbe";
            _devToolsPort = null;
            UpdateEducationDataApprovalMonitoring();
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(EducationDataApprovalReader.Reads == 0, "disconnected");

            _devToolsPort = 1234;
            UpdateEducationDataApprovalMonitoring();
            Check(EducationDataApprovalReader.Reads == 1 && _educationDataTimer.Enabled, "automatic first read after enabling");
            await RefreshEducationDataApprovalsAsync();
            Check(EducationDataApprovalReader.Reads == 1, "tick before schedule is due");
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(EducationDataApprovalReader.Reads == 2 && _notificationCenter.UnreadCount == 0, "manual initial baseline");
            EducationDataApprovalReader.Next = new("account", ["request"], [new("outgoing", "대기")], "정상");
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(_notificationCenter.Entries.Single().Kind == NotificationKind.EducationDataRequest, "incoming request");
            EducationDataApprovalReader.Next = new(null, null, null, "조회 대기");
            await RefreshEducationDataApprovalsAsync(force: true);
            EducationDataApprovalReader.Next = new("account", null, [new("outgoing", "승인")], "처리 결과 확인");
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(_notificationCenter.UnreadCount == 2 && _notificationCenter.Entries[0].Kind == NotificationKind.EducationDataResult,
                "missed result after unavailable screen");
            EducationDataApprovalReader.Next = new("account", ["request"], null, "요청 확인");
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(_notificationCenter.UnreadCount == 2, "unknown request list was interpreted as empty");

            foreach (var disconnect in new[] { false, true })
            {
                AppPreferences.Enabled = true;
                _devToolsPort = 1234;
                EducationDataApprovalReader.Next = new("account", [], [], "정상");
                UpdateEducationDataApprovalMonitoring();
                await RefreshEducationDataApprovalsAsync(force: true);
                var pending = EducationDataApprovalReader.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var inFlight = RefreshEducationDataApprovalsAsync(force: true);
                var readToken = EducationDataApprovalReader.LastToken;
                Check(!inFlight.IsCompleted, "expected pending read");
                if (disconnect) { _connectionGeneration++; _devToolsPort = null; StopEducationDataApprovalMonitoring(); }
                else { AppPreferences.Enabled = false; UpdateEducationDataApprovalMonitoring(); }
                Check(readToken.IsCancellationRequested, "stopping must cancel in-flight work");
                EducationDataApprovalReader.Pending = null;
                pending.SetResult(new("account", ["stale"], [new("stale", "반려")], "늦은 응답"));
                await inFlight;
                Check(_notificationCenter.UnreadCount == 2 && !_educationDataTimer.Enabled, "stale result or active timer");
            }
            _devToolsPort = 1234;
            AppPreferences.Enabled = true;
            EducationDataApprovalReader.Next = new("new-account", ["existing"], [new("old-result", "승인")], "정상");
            UpdateEducationDataApprovalMonitoring();
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(_notificationCenter.UnreadCount == 2, "reconnect should establish baseline quietly");
            int beforeCleanup = EducationDataApprovalReader.Reads;
            var slowCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EducationDataApprovalReader.NextCleanup = slowCleanup.Task;
            StopEducationDataApprovalMonitoring();
            UpdateEducationDataApprovalMonitoring();
            StopEducationDataApprovalMonitoring();
            UpdateEducationDataApprovalMonitoring();
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(EducationDataApprovalReader.Reads == beforeCleanup, "rapid toggles bypassed pending tab cleanup");
            slowCleanup.SetResult();
            await _educationDataCleanup;
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(EducationDataApprovalReader.Reads == beforeCleanup + 1, "monitor failed to resume after cleanup");
            var late = EducationDataApprovalReader.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var reading = RefreshEducationDataApprovalsAsync(force: true);
            AppPreferences.Office = "gbe";
            late.SetResult(new("new-account", ["late-from-jeonbuk"], [], "늦은 전북 응답"));
            await reading;
            EducationDataApprovalReader.Pending = null;
            Check(_notificationCenter.UnreadCount == 2, "a late response from another office was used");
            UpdateEducationDataApprovalMonitoring();
            _connectedEducationOfficeCode = "gbe";
            EducationDataApprovalReader.Next = new("new-account", [], [], "정상");
            UpdateEducationDataApprovalMonitoring();
            EducationDataApprovalReader.Next = new("new-account", ["request"], [new("outgoing", "승인")], "정상");
            await RefreshEducationDataApprovalsAsync(force: true);
            Check(_notificationCenter.UnreadCount == 4 && _notificationCenter.Entries.Count(e => e.EducationOfficeCode == "gbe") == 2,
                "connected regional monitor lost the source of an alert");
            Console.WriteLine("PASS: education data monitor");
        }
    }
}
`;
