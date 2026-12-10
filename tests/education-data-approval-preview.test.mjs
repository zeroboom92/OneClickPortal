import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { copyFile, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import test from 'node:test';
import { promisify } from 'node:util';

const run = promisify(execFile);
const source = name => new URL('../' + name, import.meta.url);

test('the standalone approval simulation runs before browser, installation and single-instance setup', async () => {
  const program = await readFile(source('Program.cs'), 'utf8');
  const preview = program.indexOf('"--education-data-approval-preview"');
  const exit = program.indexOf('return;', program.indexOf('Application.Run(simulation);', preview));
  assert.ok(preview >= 0 && exit > preview);
  assert.match(program.slice(preview, exit), /new EducationDataApprovalPreviewForm\(office\);\s*Application.Run\(simulation\);/);
  for (const setup of ['PreviewInstanceGuard.TryAcquire', 'VelopackApp.Build', 'SingleInstanceCoordinator.TryAcquire'])
    assert.ok(program.indexOf(setup) > exit, setup);
});

test('standalone controls simulate changes and open the matching list only after a notification click',
  { timeout: 100_000 }, async () => {
    const dir = await mkdtemp(join(tmpdir(), 'oneclick-education-approval-preview-'));
    try {
      for (const name of ['NotificationCenter.cs', 'NotificationCenterForm.cs', 'EducationOffice.cs', 'EducationDataPreviewNavigation.cs'])
        await copyFile(source(name), join(dir, name));
      const formSource = await readFile(source('EducationDataApprovalPreviewForm.cs'), 'utf8');
      // Run the real modeless form path without showing a CI window over the user's desktop.
      await writeFile(join(dir, 'EducationDataApprovalPreviewForm.cs'),
        formSource.replace('window.Show(this);', 'window.Opacity = 0; window.Show(this);'));
      await writeFile(join(dir, 'Probe.csproj'), `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
        <TargetFramework>net8.0-windows</TargetFramework><OutputType>Exe</OutputType><UseWindowsForms>true</UseWindowsForms>
        <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>`);
      await writeFile(join(dir, 'Probe.cs'), probe);
      const { stdout } = await run('dotnet', ['run', '--project', join(dir, 'Probe.csproj'), '--configuration', 'Release'],
        { timeout: 90_000 }).catch(error => { throw new Error([error.message, error.stdout, error.stderr].join('\n')); });
      assert.match(stdout, /preview passed/);
    } finally {
      assert.equal(dirname(resolve(dir)), resolve(tmpdir()));
      assert.ok(basename(dir).startsWith('oneclick-education-approval-preview-'));
      await rm(dir, { recursive: true, force: true });
    }
  });

const probe = String.raw`
using System.Reflection;
namespace BrowserThumbnailPrototype;
internal static class AppLogger { public static void Info(string area, string message) => throw new Exception(message); }
internal enum PortalBrowser { Edge, Chrome }
internal enum DevToolsProbeStatus { Ready, Ambiguous, NoPortalTarget }
internal sealed record DevToolsPortProbe(DevToolsProbeStatus Status);
internal sealed record DevToolsDiscoveryResult(int? Port, IReadOnlyList<DevToolsPortProbe> Probes);
internal static class DevToolsDiscovery {
    public static DevToolsProbeStatus Status = DevToolsProbeStatus.NoPortalTarget;
    public static int Calls;
    public static Task<DevToolsDiscoveryResult> InspectPortalPortsAsync(EducationOffice office, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (office.Code != "gbe") throw new Exception("unexpected office");
        Calls++;
        return Task.FromResult(new DevToolsDiscoveryResult(Status == DevToolsProbeStatus.Ready ? 9228 : null, [new(Status)]));
    }
}
internal static class BrowserEndpointOwner {
    public static bool IsEdge;
    public static Task<uint?> ResolveProcessIdAsync(int port, PortalBrowser browser, CancellationToken token) =>
        Task.FromResult<uint?>(port == 9228 ? 321U : null);
    public static bool IsBrowserProcess(uint pid, PortalBrowser browser) => pid == 321 && browser == PortalBrowser.Edge && IsEdge;
}
internal sealed record BrowserWindowItem(IntPtr Handle, string ProcessName);
internal static class BrowserWindowFinder {
    public static BrowserWindowItem[] FindVisibleBrowserWindows() => [new(new(12), "msedge"), new(new(34), "msedge")];
}
internal static class NativeMethods {
    public static uint GetWindowThreadProcessId(IntPtr window, out uint pid) {
        pid = window == new IntPtr(34) ? 321U : 44U;
        return 1;
    }
}
internal static class BrowserForeground {
    public static List<uint> Grants { get; } = [];
    public static bool GrantToBrowser(IntPtr window, int port, string name) {
        if (port != 9228 || name != "msedge" || window != new IntPtr(34)) throw new Exception("unexpected foreground grant");
        Grants.Add(321U);
        return true;
    }
    public static Task EnsureWindowForegroundAsync(IntPtr window, int port, CancellationToken token) {
        if (port != 9228 || window != new IntPtr(34)) throw new Exception("unverified navigation window");
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
internal sealed record WorkflowResult(IntPtr ForegroundWindow);
internal sealed class PortalWorkflowController(int port, EducationOffice office, Action<string> report) {
    public static List<bool> Opened { get; } = [];
    public Task<WorkflowResult> OpenEducationDataApprovalAsync(bool incoming, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (port != 9228 || office.Code != "gbe") throw new Exception("unexpected navigation target");
        Opened.Add(incoming);
        return Task.FromResult(new WorkflowResult(new(34)));
    }
}
internal static class MessageBox {
    public static string Last = "";
    public static DialogResult Show(Form owner, string message, string title, MessageBoxButtons buttons, MessageBoxIcon icon) {
        Last = message;
        return DialogResult.OK;
    }
}
internal sealed class NotifyIcon : IDisposable {
    public Icon? Icon { get; set; }
    public string Text { get; set; } = "";
    public bool Visible { get; set; }
    public bool Disposed { get; private set; }
    public List<(string Title, string Text)> Sent { get; } = [];
    public event EventHandler? Click, BalloonTipClicked;
    public void OpenFromTray() => Click?.Invoke(this, EventArgs.Empty);
    public void OpenFromBalloon() => BalloonTipClicked?.Invoke(this, EventArgs.Empty);
    public void ShowBalloonTip(int timeout, string title, string text, ToolTipIcon icon) {
        if (!Visible || Disposed || Icon == null || icon != ToolTipIcon.Info) throw new Exception("invalid tray state");
        Sent.Add((title, text));
    }
    public void Dispose() { Visible = false; Disposed = true; }
}
internal static class Probe {
    static T Field<T>(Form form, string name) =>
        (T)form.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
    static IEnumerable<Control> Children(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => Children(child).Prepend(child));
    static void Check(bool condition, string name) { if (!condition) throw new Exception(name); }
    [STAThread] static void Main() {
        ApplicationConfiguration.Initialize();
        string path;
        NotifyIcon tray;
        NotificationCenterForm notificationWindow;
        using (var form = new EducationDataApprovalPreviewForm(EducationOfficeCatalog.GetByCode("gbe")) { Opacity = 0, ShowInTaskbar = false }) {
            Check(form.Text.StartsWith("경북 교데통"), "regional simulation");
            form.Show();
            var controls = Children(form).ToList();
            var buttons = controls.OfType<Button>().ToDictionary(button => button.Text);
            var grid = controls.OfType<DataGridView>().Single();
            var summary = controls.OfType<Label>().Single(label => label.AccessibleName == "조회 결과");
            var center = Field<NotificationCenter>(form, "_center");
            tray = Field<NotifyIcon>(form, "_previewTray");
            path = Field<string>(form, "_historyPath");
            Check(Path.GetFullPath(Path.GetDirectoryName(path)!) == Path.GetFullPath(Path.TrimEndingDirectorySeparator(Path.GetTempPath())), "temporary location");
            void Click(string text) => buttons[text].PerformClick();
            int Total(NotificationKind kind) => center.Entries.Where(e => e.Kind == kind).Sum(e => e.ItemCount);
            void New(int count) => Check(summary.Text.Contains("알림 " + count + "건"), summary.Text);
            Check(grid.Rows.Count == 0 && !tray.Visible && tray.Sent.Count == 0, "silent initial baseline");
            Click("받은 요청 1건 추가"); New(1);
            Check(Total(NotificationKind.EducationDataRequest) == 1 && grid.Rows.Count > 0, "request");
            Check(tray.Visible && tray.Sent.Single().Title == "[모의] 교데통 내부승인 요청", "labeled Windows request");
            Click("같은 데이터 다시 조회"); New(0);
            Check(tray.Sent.Count == 1, "unchanged request posted another balloon");
            Click("보낸 요청 → 승인"); New(1);
            Click("보낸 요청 → 승인"); New(0);
            Click("보낸 요청 → 반려"); New(1);
            Check(Total(NotificationKind.EducationDataResult) == 2, "results");
            Check(tray.Sent.Count == 3 && tray.Sent.Skip(1).All(item => item.Title == "[모의] 교데통 내부승인 처리 결과"),
                "labeled result balloons");
            Click("알림센터 열기");
            notificationWindow = form.OwnedForms.OfType<NotificationCenterForm>().Single();
            var list = Children(notificationWindow).OfType<ListBox>().Single();
            Check(list.Items.Count == 3 && Children(notificationWindow).OfType<Label>()
                .Any(label => label.Text.Contains("교데통 모의 알림")), "real isolated notification center");
            tray.OpenFromBalloon();
            tray.OpenFromTray();
            Click("알림센터 열기");
            Check(form.OwnedForms.Single() == notificationWindow, "duplicate windows");
            Check(DevToolsDiscovery.Calls == 0 && PortalWorkflowController.Opened.Count == 0, "no navigation before explicit row click");
            void ClickRow(string title) {
                var index = Enumerable.Range(0, list.Items.Count).First(i => list.Items[i]!.ToString()!.Contains(title));
                typeof(NotificationCenterForm).GetMethod("OpenEntry", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(notificationWindow, [index]);
            }
            ClickRow("처리 결과");
            Check(center.UnreadCount == 3 && list.Items.Count == 3 && MessageBox.Last.Contains("로그인"), "disconnected click retains row and explains retry");
            DevToolsDiscovery.Status = DevToolsProbeStatus.Ambiguous;
            ClickRow("처리 결과");
            Check(center.UnreadCount == 3 && MessageBox.Last.Contains("여러 개"), "ambiguous browser");
            DevToolsDiscovery.Status = DevToolsProbeStatus.Ready;
            ClickRow("처리 결과");
            Check(center.UnreadCount == 3 && MessageBox.Last.Contains("Edge") && PortalWorkflowController.Opened.Count == 0
                && BrowserForeground.Grants.Count == 0, "unsupported process");
            BrowserEndpointOwner.IsEdge = true;
            ClickRow("처리 결과");
            Check(center.UnreadCount == 2 && list.Items.Count == 2 && PortalWorkflowController.Opened.SequenceEqual([false]),
                "retry opens outgoing result list");
            ClickRow("새 요청");
            Check(center.UnreadCount == 1 && list.Items.Count == 1 && PortalWorkflowController.Opened.SequenceEqual([false, true])
                && BrowserForeground.Grants.SequenceEqual([321U, 321U]),
                "request opens incoming processing list");
            notificationWindow.Close();
            tray.OpenFromBalloon();
            notificationWindow = form.OwnedForms.OfType<NotificationCenterForm>().Single();
            list = Children(notificationWindow).OfType<ListBox>().Single();
            using var other = new EducationDataApprovalPreviewForm(EducationOfficeCatalog.GetByCode("jbe"));
            Check(Field<NotificationCenter>(other, "_center").Entries.Count == 0 && Field<string>(other, "_historyPath") != path, "independent instances");
            Click("처음부터 다시 시험");
            Check(center.Entries.Count == 0 && grid.Rows.Count == 0 && tray.Sent.Count == 3 && !tray.Visible, "silent reset");
            Click("받은 요청 1건 추가"); New(1);
            var officePicker = controls.OfType<ComboBox>().Single();
            Check(officePicker.Items.Count == 17, "all 17 offices selectable");
            foreach (var office in EducationOfficeCatalog.All.Where(office => office.Code != "gbe"))
            {
                officePicker.SelectedItem = office;
                Check(form.Text.StartsWith(office.Name + " 교데통") && center.Entries.Count == 0
                    && grid.Rows.Count == 0 && list.Items.Count == 0, "switch clears the former office's simulated entries");
                Click("받은 요청 1건 추가"); New(1);
                Click("보낸 요청 → 승인"); New(1);
                Check(center.Entries.Count == 2 && center.Entries.All(e => e.EducationOfficeCode == office.Code),
                    "the selected office owns both simulated events");
            }
            Check(File.Exists(path), "temporary test history");
            form.Close();
        }
        Check(!File.Exists(path) && notificationWindow.IsDisposed && tray.Disposed && !tray.Visible, "preview cleanup");
        Console.WriteLine("preview passed");
    }
}
`;
