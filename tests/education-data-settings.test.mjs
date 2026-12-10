import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { copyFile, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import test from 'node:test';
import { promisify } from 'node:util';

const run = promisify(execFile);
const main = await readFile(new URL('../MainForm.cs', import.meta.url), 'utf8');

// Production methods are indented four spaces and their nested blocks eight or more.
function method(signature) {
  const start = main.indexOf('    ' + signature);
  const end = main.indexOf('\n    }', start);
  assert.ok(start >= 0 && end > start, signature);
  return main.slice(start, end + '\n    }'.length);
}

test('the settings event is wired before showing the dialog and only OK persists the choice', () => {
  const settings = method('private void OpenSettings()');
  const subscribe = settings.indexOf('dialog.EducationDataOpenRequested +=');
  const prepare = settings.indexOf('OpenEducationDataFromSettingsAsync(dialog)', subscribe);
  const saveGuard = settings.indexOf('if (dialog.ShowDialog(this) != DialogResult.OK) return;');
  const write = settings.indexOf('AppPreferences.SetEducationDataNotificationsEnabled(');
  assert.ok(subscribe >= 0 && prepare > subscribe && saveGuard > prepare && write > saveGuard);
});

test('regional WinForms preferences stay independent and only the connected office opens immediately',
  { skip: process.platform !== 'win32', timeout: 90_000 }, async () => {
    const folder = await mkdtemp(join(tmpdir(), 'oneclick-education-data-settings-'));
    try {
      for (const name of ['SettingsForm.cs', 'DisplayModePreview.cs', 'EducationOffice.cs']) {
        await copyFile(new URL('../' + name, import.meta.url), join(folder, name));
      }
      const project = join(folder, 'Probe.csproj');
      await writeFile(project, '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0-windows</TargetFramework><UseWindowsForms>true</UseWindowsForms><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>');
      await writeFile(join(folder, 'Program.cs'), probe.replace('/* SETTINGS_OPEN */',
        method('private async Task OpenEducationDataFromSettingsAsync(SettingsForm dialog)'))
        .replace('/* OPEN_DIALOG */', method('private void OpenSettings()')
          .replace('dialog.ShowDialog(this)', 'DriveDialog(dialog)')));
      const result = await run('dotnet', ['run', '--project', project, '--configuration', 'Release', '--nologo'],
        { timeout: 75_000 }).catch(error => { throw new Error([error.message, error.stdout, error.stderr].join('\n')); });
      assert.match(result.stdout, /PASS: education data settings/);
    } finally {
      assert.equal(dirname(resolve(folder)), resolve(tmpdir()));
      assert.ok(basename(folder).startsWith('oneclick-education-data-settings-'));
      await rm(folder, { recursive: true, force: true });
    }
  });

const probe = String.raw`
using System.Reflection;
using BrowserThumbnailPrototype;

namespace BrowserThumbnailPrototype;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var owner = new MainForm();
        owner.Run();
        Console.WriteLine("PASS: education data settings");
    }
}

class MainForm : Form
{
    int? _devToolsPort = 1234;
    string? _connectedEducationOfficeCode = "jbe";
    long _connectionGeneration;
    bool _isClosing;
    bool _workflowRunning;
    IntPtr _sourceWindow = new(42);
    readonly SemaphoreSlim _portalOperationGate = new(1, 1);
    CancellationTokenSource? _settingsEducationDataOpen;
    bool IsBrowserConnected() => _sourceWindow != IntPtr.Zero && _devToolsPort.HasValue;
    readonly PortalDisplayMode _displayMode = PortalDisplayMode.TopDock;
    DockStub? _topDock => null;
    BackgroundStub? _background => null;
    void SetConnectionStatus(string message) {}
    void SetStatus(string message) {}
    void ApplyWindowOpacity() {}
    void ApplyDisplayMode(PortalDisplayMode mode) {}
    void UpdateAutoRefreshTimer() {}
    void CloseApprovalMenu() {}
    void RefreshApprovalActionPresentation() {}
    void DisconnectBrowser() { _devToolsPort = null; _connectedEducationOfficeCode = null; _connectionGeneration++; }
    Action<SettingsForm> drive = _ => throw new Exception("unexpected settings dialog");
    DialogResult DriveDialog(SettingsForm dialog)
    {
        drive(dialog);
        typeof(Form).GetMethod("OnFormClosed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(dialog, [new FormClosedEventArgs(CloseReason.UserClosing)]);
        return dialog.DialogResult;
    }

    /* SETTINGS_OPEN */
    /* OPEN_DIALOG */

    static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    static T Field<T>(SettingsForm form, string name) where T : Control =>
        (T)typeof(SettingsForm).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
    static void Click(CheckBox control) => typeof(CheckBox)
        .GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, [EventArgs.Empty]);
    static void Finish(Task task)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(3)) {
            Application.DoEvents();
            Thread.Sleep(1);
        }
        Check(task.IsCompleted, "immediate open did not finish");
        task.GetAwaiter().GetResult();
    }
    void FinishDialogOpen()
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (_settingsEducationDataOpen != null && timer.Elapsed < TimeSpan.FromSeconds(3)) {
            Application.DoEvents();
            Thread.Sleep(1);
        }
        Check(_settingsEducationDataOpen == null, "pending dialog open did not finish");
    }

    public void Run()
    {
        using var fresh = new SettingsForm(false, false, false, false, "jbe", 100, PortalDisplayMode.TopDock);
        Check(!fresh.EducationDataNotificationsEnabled, "default must be off");
        using var form = new SettingsForm(false, false, false, false, "jbe", 100,
            PortalDisplayMode.TopDock, readEducationDataPreference: code => code == "jbe");
        var office = Field<ComboBox>(form, "_educationOfficeComboBox");
        var check = Field<CheckBox>(form, "_educationDataNotificationsCheckBox");
        int requests = 0;
        Task lastRequest = Task.CompletedTask;
        form.EducationDataOpenRequested += (_, _) => {
            requests++;
            lastRequest = OpenEducationDataFromSettingsAsync(form);
        };
        Check(check.Checked && requests == 0, "restored check");
        foreach (var region in EducationOfficeCatalog.All)
        {
            office.SelectedItem = region;
            Check(check.Enabled && check.Checked == (region.Code == "jbe"), region.Code + " restored wrong opt-in");
            Check(check.Text.Contains(region.Name), region.Code + " displayed another office label");
        }
        office.SelectedItem = EducationOfficeCatalog.GetByCode("jbe");
        Check(check.Enabled && check.Checked && requests == 0, "restoration opened a tab");
        Click(check);
        Check(!check.Checked && requests == 0, "uncheck opened a tab");
        Click(check);
        Finish(lastRequest);
        Check(check.Checked && requests == 1 && PortalWorkflowController.Calls == 1,
            "direct check should open before the dialog is saved");

        _devToolsPort = null;
        Click(check);
        Click(check);
        Finish(lastRequest);
        Check(PortalWorkflowController.Calls == 1, "opening without a connected port");
        _devToolsPort = 1234;
        _connectedEducationOfficeCode = "sen";
        Click(check);
        Click(check);
        Finish(lastRequest);
        Check(PortalWorkflowController.Calls == 1, "new dialog choice cannot act on another office connection");
        _connectedEducationOfficeCode = "jbe";

        _portalOperationGate.Wait();
        Click(check);
        Click(check);
        var queued = lastRequest;
        _connectionGeneration++;
        _portalOperationGate.Release();
        Finish(queued);
        Check(PortalWorkflowController.Calls == 1, "stale connection while waiting");

        PortalWorkflowController.Pending = new();
        Click(check);
        Click(check);
        var first = lastRequest;
        Click(check);
        Click(check);
        var second = lastRequest;
        PortalWorkflowController.Pending.SetResult(true);
        Finish(Task.WhenAll(first, second));
        Check(PortalWorkflowController.Calls == 2, "repeated check while opening produced multiple calls");

        PortalWorkflowController.Pending = null;
        drive = dialog => {
            Click(Field<CheckBox>(dialog, "_educationDataNotificationsCheckBox"));
            Check(PortalWorkflowController.Calls == 3 && !AppPreferences.Enabled, "click before cancel");
            dialog.DialogResult = DialogResult.Cancel;
        };
        OpenSettings();
        Check(!AppPreferences.Enabled, "cancel must leave preference off");
        _portalOperationGate.Wait();
        drive = dialog => {
            Click(Field<CheckBox>(dialog, "_educationDataNotificationsCheckBox"));
            dialog.DialogResult = DialogResult.Cancel;
        };
        OpenSettings();
        _portalOperationGate.Release();
        FinishDialogOpen();
        Check(!AppPreferences.Enabled && PortalWorkflowController.Calls == 3, "cancel before a queued tab opens");
        _workflowRunning = true;
        drive = dialog => {
            Click(Field<CheckBox>(dialog, "_educationDataNotificationsCheckBox"));
            dialog.DialogResult = DialogResult.OK;
        };
        OpenSettings();
        Check(AppPreferences.Enabled && PortalWorkflowController.Calls == 3, "save while busy");
        drive = dialog => {
            Check(dialog.EducationDataNotificationsEnabled, "restored saved preference");
            dialog.DialogResult = DialogResult.Cancel;
        };
        OpenSettings();
        _workflowRunning = false;
        FinishDialogOpen();
        Check(PortalWorkflowController.Calls == 4, "cancel from a second dialog discarded a saved open request");

        drive = dialog => {
            var selected = Field<ComboBox>(dialog, "_educationOfficeComboBox");
            var toggle = Field<CheckBox>(dialog, "_educationDataNotificationsCheckBox");
            selected.SelectedItem = EducationOfficeCatalog.GetByCode("gbe");
            Check(!toggle.Checked, "Jeonbuk opt-in transferred to Gyeongbuk");
            Click(toggle);
            Check(PortalWorkflowController.Calls == 4, "Gyeongbuk opened in connected Jeonbuk");
            selected.SelectedItem = EducationOfficeCatalog.GetByCode("jbe");
            Check(toggle.Checked, "lost saved Jeonbuk opt-in");
            Click(toggle);
            selected.SelectedItem = EducationOfficeCatalog.GetByCode("gbe");
            Check(toggle.Checked && PortalWorkflowController.Calls == 4, "pending Gyeongbuk choice lost or opened on switch");
            dialog.DialogResult = DialogResult.Cancel;
        };
        OpenSettings();
        Check(AppPreferences.Office == "jbe" && AppPreferences.Enabled && !AppPreferences.AreEducationDataNotificationsEnabled("gbe"),
            "cancel persisted pending changes");

        drive = dialog => {
            var selected = Field<ComboBox>(dialog, "_educationOfficeComboBox");
            var toggle = Field<CheckBox>(dialog, "_educationDataNotificationsCheckBox");
            Click(toggle);
            selected.SelectedItem = EducationOfficeCatalog.GetByCode("gbe");
            Click(toggle);
            dialog.DialogResult = DialogResult.OK;
        };
        OpenSettings();
        Check(!AppPreferences.Enabled && AppPreferences.Office == "gbe" && AppPreferences.AreEducationDataNotificationsEnabled("gbe")
            && _devToolsPort is null && PortalWorkflowController.Calls == 4, "save did not persist regional choices independently");

        _connectedEducationOfficeCode = "gbe";
        _devToolsPort = 1234;
        drive = dialog => {
            var toggle = Field<CheckBox>(dialog, "_educationDataNotificationsCheckBox");
            Check(toggle.Checked, "saved Gyeongbuk opt-in not restored");
            Click(toggle);
            Click(toggle);
            Check(PortalWorkflowController.Calls == 5 && PortalWorkflowController.LastOffice == "gbe", "Gyeongbuk did not open immediately");
            Click(toggle);
            _portalOperationGate.Wait();
            Click(toggle);
            Field<ComboBox>(dialog, "_educationOfficeComboBox").SelectedItem = EducationOfficeCatalog.GetByCode("jbe");
            Click(toggle);
            _portalOperationGate.Release();
            FinishDialogOpen();
            Check(PortalWorkflowController.Calls == 5, "queued open used the previous region after a switch");
            dialog.DialogResult = DialogResult.Cancel;
        };
        OpenSettings();
    }
}

enum PortalBrowser { Edge, Chrome }
enum PortalDisplayMode { TopDock, FloatingWindow }
static class UpdateAnnouncement {
    public static string CurrentVersion => "1.0";
    public static void Show(Form owner, bool force, bool showSettingsButton) {}
}
record UsageSummary(int ActiveUsers);
static class UsageTelemetry {
    public static Task<UsageSummary?> GetUsageSummaryAsync() => throw new Exception("unexpected telemetry");
}
static class AppPreferences {
    public static string Office = "jbe";
    static readonly Dictionary<string, bool> Regional = new();
    public static bool Enabled => AreEducationDataNotificationsEnabled("jbe");
    public static string GetEducationOfficeCode() => Office;
    public static void SetEducationOfficeCode(string code) => Office = code;
    public static bool AreEducationDataNotificationsEnabled(string officeCode) => Regional.GetValueOrDefault(officeCode);
    public static bool IsNiceApprovalMenuEnabled() => false;
    public static void SetNiceApprovalMenuEnabled(bool value) {}
    public static void SetEducationDataNotificationsEnabled(string officeCode, bool enabled) => Regional[officeCode] = enabled;
    public static bool IsWindowsStartupEnabled() => false;
    public static bool IsPortalAutoRefreshEnabled() => false;
    public static bool IsUsageTelemetryEnabled() => false;
    public static bool IsAlwaysOnTopEnabled() => false;
    public static int GetWindowOpacityPercent() => 100;
    public static PortalBrowser GetLoginBrowser() => PortalBrowser.Edge;
    public static void SetWindowsStartupEnabled(bool value) {}
    public static void SetPortalAutoRefreshEnabled(bool value) {}
    public static void SetUsageTelemetryEnabled(bool value) {}
    public static void SetAlwaysOnTopEnabled(bool value) {}
    public static void SetWindowOpacityPercent(int value) {}
    public static void SetDisplayMode(PortalDisplayMode value) {}
    public static void SetLoginBrowser(PortalBrowser value) {}
}
class DockStub {
    public bool Enabled => false;
    public bool IsExpanded => false;
    public IDisposable? SuspendAutoHide() => null;
    public void SetExpanded(bool expanded) {}
}
class BackgroundStub { public void SetOpacityPercent(int value) {} }
static class AppLogger {
    public static void Info(string category, string message) {}
    public static void Error(string category, string message, Exception error) {}
}
class PortalWorkflowController(int port, EducationOffice office, Action<string> report) {
    public static int Calls;
    public static string? LastOffice;
    public static TaskCompletionSource<bool>? Pending;
    public Task<bool> TryPrepareEducationDataAsync(CancellationToken token) {
        if (port != 1234 || office.Code != AppPreferences.Office) throw new Exception("unexpected browser");
        token.ThrowIfCancellationRequested();
        Calls++;
        LastOffice = office.Code;
        return Pending?.Task.WaitAsync(token) ?? Task.FromResult(true);
    }
}
`;
