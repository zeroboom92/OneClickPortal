import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, writeFile, rm } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { execFile } from 'node:child_process';

const run = promisify(execFile);
const root = fileURLToPath(new URL('../', import.meta.url));
const xml = value => value.replaceAll('&', '&amp;').replaceAll('"', '&quot;');

test('all 34 previous announcement entries remain unchanged behind the new release', async () => {
  const history = await readFile(join(root, 'UpdateHistory.cs'), 'utf8');
  const marker = 'new("1.4.9", new DateOnly(2026, 12, 10),';
  assert.ok(history.includes(marker));
  const preserved = history.slice(history.indexOf(marker)).replaceAll('\r\n', '\n').trim();
  assert.equal(createHash('sha256').update(preserved).digest('hex'),
    '6b8e6b572b077c5e4c0c03b4d392616919d99cfb9af94befa5a9406ffa3d86ef',
    'A preceding release entry or its immutable history helpers changed.');
});

test('normal startup opens the full closure letter before update checks and the preview is isolated', async () => {
  const [program, project, form] = await Promise.all(
    ['Program.cs', 'BrowserThumbnailPrototype.csproj', 'UpdateAnnouncementForm.cs']
      .map(file => readFile(join(root, file), 'utf8')));
  assert.match(program, /mainForm\.Shown\s*\+=[^{]+\{\s*mainForm\.ShowUpdateAnnouncement\(\);/);
  const preview = program.match(/if \(args\.Contains\("--closure-preview"[^{}]+\{([\s\S]*?)\n        \}/);
  assert.ok(preview && preview.index < program.indexOf('VelopackApp.Build()'));
  assert.match(preview[1], /notice\.ShowDialog\(\);\s*return;/);
  assert.doesNotMatch(preview[1], /MainForm|AppPreferences|UsageTelemetry|AppUpdater/);

  const resource = project.match(/<EmbeddedResource Include="([^"]+)"\s+LogicalName="OneClickPortal\.ServiceClosure\.png"/);
  assert.ok(resource);
  const letter = await readFile(join(root, ...resource[1].split(/[\\/]/)));
  assert.equal(createHash('sha256').update(letter).digest('hex'), 'a5277299f08ee21aaad6a2a48b7e84963b1dd5a3733dd270391f64bfa754d66b');
  assert.deepEqual([letter.readUInt32BE(16), letter.readUInt32BE(20)], [2048, 3072]);
  assert.match(form, /GetManifestResourceStream\("OneClickPortal\.ServiceClosure\.png"\)/);
  assert.match(form, /PictureBoxSizeMode\.Zoom/);
  assert.match(form, /_largeText\.Text = UpdateAnnouncement\.FullText;/);
  assert.match(form, /ShowText\(_letter\.Image is null\);/);
});

test('the service closure notice has its own acknowledgement and preserves release history',
  { timeout: 120_000 }, async () => {
    const directory = await mkdtemp(join(tmpdir(), 'oneclick-announcement-version-'));
    try {
      const project = join(directory, 'Probe.csproj');
      await writeFile(project, `<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0-windows</TargetFramework><UseWindowsForms>true</UseWindowsForms><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><Version>9.9.9</Version><AssemblyVersion>9.9.9.0</AssemblyVersion><InformationalVersion>9.9.9</InformationalVersion></PropertyGroup>
        <ItemGroup>
          ${['UpdateAnnouncement.cs', 'UpdateHistory.cs'].map(name =>
            `<Compile Include="${xml(resolve(root, name))}" Link="${name}" />`).join('\n')}
        </ItemGroup>
      </Project>`);
      await writeFile(join(directory, 'Program.cs'), probe);
      const result = await run('dotnet', ['run', '--project', project, '--configuration', 'Release'],
        { timeout: 100_000, maxBuffer: 1024 * 1024 }).catch(error => {
          assert.fail([error.message, error.stdout, error.stderr].filter(Boolean).join('\n'));
        });
      assert.match(result.stdout,
        /PASS: installed version, closure notice, acknowledgement, manual replay, preview isolation/);
    } finally {
      assert.equal(dirname(resolve(directory)), resolve(tmpdir()));
      assert.ok(basename(directory).startsWith('oneclick-announcement-version-'));
      await rm(directory, { recursive: true, force: true });
    }
  });

const probe = String.raw`
using BrowserThumbnailPrototype;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        void Reset(string? acknowledged, bool? nextHidden = null)
        {
            AppPreferences.Acknowledged = acknowledged;
            AppPreferences.Reads = 0;
            AppPreferences.Writes.Clear();
            UpdateAnnouncementForm.Shown = 0;
            UpdateAnnouncementForm.InitialHidden = false;
            UpdateAnnouncementForm.NextHidden = nextHidden;
            UpdateAnnouncementForm.NextOpenSettings = false;
        }

        Check(UpdateAnnouncement.CurrentVersion == "9.9.9", "Installed version must come from the assembly.");
        Check(UpdateHistory.Current.Version == "1.4.9" && UpdateHistory.Releases.Count == 34
            && UpdateHistory.Releases[1].Version == "1.4.8" && UpdateHistory.Releases[2].Version == "1.4.6"
            && UpdateHistory.Releases[3].Version == "1.4.3" && UpdateHistory.Releases[4].Version == "1.4.0"
            && UpdateHistory.Current.Title == "전국 교데통 내부승인 알림"
            && UpdateHistory.Current.Summary == "설정에서 소속 교육청을 선택하고 ‘교데통 알림 받기’를 켜세요.\n시험운영 중 문제가 생기면 aa73667250@gmail.com으로 문의해 주세요.",
            "The approval announcement must precede the preserved earlier history with the reviewed content.");
        const string closure = "closure-2026-12-31";
        Check(UpdateAnnouncement.AnnouncementVersion == closure, "Closure notice identity changed.");
        Check(UpdateAnnouncement.Title == "원클릭업무포털 서비스 종료 안내"
            && UpdateAnnouncement.Summary.Contains("2026년 12월 31일"), "Closure notice title or date missing.");
        Check(UpdateAnnouncement.FullText == "원클릭업무포털 서비스 종료 안내\r\n\r\n안녕하세요. 원클릭업무포털 개발자 온영범입니다.\r\n\r\n2026년 12월 31일(목)을 마지막으로 원클릭업무포털 서비스를 종료합니다.\r\n\r\n최근 나이스에 올라온 정보 유출 주의 안내를 계기로 프로그램 운영에 따르는 보안 책임을 다시 생각했습니다. 개인 개발자로서 지속적인 보안 관리에 한계가 있어 고심 끝에 내린 결정입니다.\r\n\r\n2027년 1월 1일부터 프로그램 배포와 업데이트, 오류 수정 및 사용자 지원을 중단하고자 합니다.\r\n\r\n중단 이후의 사용은 개인의 선택에 맡깁니다.\r\n\r\n복무 신청을 할 때마다 같은 메뉴를 여러 번 눌러야 하는 불편을 덜고 싶어 만든 작은 프로그램이었습니다. 업무가 한결 편해졌다는 선생님들의 말씀이 개발을 이어 가는 가장 큰 힘이었습니다.\r\n\r\n그동안 보내 주신 관심과 응원에 진심으로 감사드립니다. 새해에도 늘 건강하시고 행복하시기를 기원합니다.\r\n\r\n원클릭업무포털 개발자 온영범 드림",
            "Text view and approved letter differ.");
        var paragraphs = UpdateAnnouncement.FullText.Split(Environment.NewLine + Environment.NewLine);
        Check(paragraphs[4] == "2027년 1월 1일부터 프로그램 배포와 업데이트, 오류 수정 및 사용자 지원을 중단하고자 합니다."
            && paragraphs[5] == "중단 이후의 사용은 개인의 선택에 맡깁니다."
            && paragraphs[6].StartsWith("복무 신청"), "Large-text notice differs from the revised letter.");
        Check(!UpdateAnnouncement.ShouldShow(closure), "An acknowledged closure notice was shown again.");

        // Only the owner object is constructed. The dialog and preferences below
        // are in-memory stubs; no native window is shown and no registry is used.
        using var owner = new Form();
        Check(!owner.Visible && !owner.IsHandleCreated, "The test owner unexpectedly created a native window.");

        foreach (var previous in new string?[] { null, "1.3.2", "1.4.0", "1.4.3", "1.4.6", "1.4.8", "1.4.9", "1.4.10", "9.9.9" })
        {
            Reset(previous);
            Check(UpdateAnnouncement.ShouldShow(previous) && !UpdateAnnouncement.Show(owner)
                && UpdateAnnouncementForm.Shown == 1 && !UpdateAnnouncementForm.InitialHidden
                && AppPreferences.Writes.Count == 0,
                $"The closure notice was hidden or the prior choice '{previous}' changed without consent.");
        }

        Reset(closure);
        Check(!UpdateAnnouncement.Show(owner) && UpdateAnnouncementForm.Shown == 0
            && AppPreferences.Writes.Count == 0, "An acknowledged closure notice was displayed or saved again.");

        Reset(null, nextHidden: true);
        UpdateAnnouncementForm.NextOpenSettings = true;
        Check(UpdateAnnouncement.Show(owner) && UpdateAnnouncementForm.Shown == 1,
            "An unacknowledged announcement did not follow its normal settings action.");
        Check(AppPreferences.Writes.SequenceEqual(new string?[] { closure }),
            "The hide choice was saved against the installed version instead of the announcement version.");

        Reset(closure);
        UpdateAnnouncement.Show(owner, force: true);
        Check(UpdateAnnouncementForm.Shown == 1 && UpdateAnnouncementForm.InitialHidden
            && AppPreferences.Writes.Count == 0, "Manual replay lost or rewrote the existing hide choice.");

        Reset(closure, nextHidden: false);
        UpdateAnnouncement.Show(owner, force: true);
        Check(UpdateAnnouncementForm.InitialHidden && AppPreferences.Writes.SequenceEqual(new string?[] { null }),
            "Unchecking the hide choice during manual replay did not clear it.");

        Reset(closure, nextHidden: true);
        UpdateAnnouncement.Show(owner, preview: true);
        Check(UpdateAnnouncementForm.Shown == 1 && !UpdateAnnouncementForm.InitialHidden
            && AppPreferences.Reads == 0 && AppPreferences.Writes.Count == 0,
            "Preview read or changed saved preferences.");

        Reset(closure);
        UpdateAnnouncementForm.NextOpenSettings = true;
        Check(!UpdateAnnouncement.Show(owner, force: true, showSettingsButton: false)
            && UpdateAnnouncementForm.Shown == 1 && AppPreferences.Writes.Count == 0,
            "Replaying from settings unexpectedly requested a second settings window or changed the hide choice.");
        Check(!owner.Visible && !owner.IsHandleCreated && AppLogger.Errors.Count == 0,
            "The probe showed a real window or the production code swallowed an error.");
        Console.WriteLine("PASS: installed version, closure notice, acknowledgement, manual replay, preview isolation");
    }
}

namespace BrowserThumbnailPrototype
{
    internal static class AppPreferences
    {
        internal static string? Acknowledged;
        internal static int Reads;
        internal static List<string?> Writes { get; } = new();
        internal static string? GetLastAcknowledgedUpdateVersion() { Reads++; return Acknowledged; }
        internal static void SetLastAcknowledgedUpdateVersion(string? value) { Writes.Add(value); Acknowledged = value; }
    }

    internal static class AppLogger
    {
        internal static List<Exception> Errors { get; } = new();
        internal static void Error(string category, string message, Exception error) => Errors.Add(error);
    }

    internal sealed class UpdateAnnouncementForm(bool showSettingsButton) : IDisposable
    {
        internal static int Shown;
        internal static bool InitialHidden;
        internal static bool? NextHidden;
        internal static bool NextOpenSettings;
        public bool TopMost { get; set; }
        public bool DoNotShowAgain { get; set; }
        public bool OpenSettingsRequested { get; private set; }
        public DialogResult ShowDialog(Form owner)
        {
            Shown++;
            InitialHidden = DoNotShowAgain;
            if (NextHidden.HasValue) DoNotShowAgain = NextHidden.Value;
            OpenSettingsRequested = showSettingsButton && NextOpenSettings;
            return DialogResult.OK;
        }
        public void Dispose() { }
    }
}
`;
