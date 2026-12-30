import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, writeFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { execFile } from 'node:child_process';

const run = promisify(execFile);
const root = fileURLToPath(new URL('../', import.meta.url));
const xml = value => value.replaceAll('&', '&amp;').replaceAll('"', '&quot;');

test('the closure notice opens on the full letter and preserves earlier illustrations and history',
  { timeout: 120_000 }, async () => {
    const directory = await mkdtemp(join(tmpdir(), 'oneclick-approval-announcement-preview-'));
    try {
      const project = join(directory, 'Probe.csproj');
      await writeFile(project, `<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0-windows</TargetFramework><UseWindowsForms>true</UseWindowsForms><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><Version>1.4.10</Version><AssemblyVersion>1.4.10.0</AssemblyVersion><InformationalVersion>1.4.10</InformationalVersion></PropertyGroup>
        <ItemGroup>${['UpdateAnnouncement.cs', 'UpdateAnnouncementForm.cs', 'UpdateFeaturePreview.cs', 'UpdateHistory.cs', 'UpdateHistoryForm.cs']
          .map(name => `<Compile Include="${xml(resolve(root, name))}" Link="${name}" />`).join('')}
          <EmbeddedResource Include="${xml(resolve(root, 'artwork/서비스종료안내_20261231/서비스종료_공지전문.png'))}" LogicalName="OneClickPortal.ServiceClosure.png" />
        </ItemGroup>
      </Project>`);
      await writeFile(join(directory, 'Program.cs'), probe);
      const result = await run('dotnet', ['run', '--project', project, '--configuration', 'Release', '--nologo'],
        { timeout: 100_000, maxBuffer: 1024 * 1024 }).catch(error => {
          assert.fail([error.message, error.stdout, error.stderr].filter(Boolean).join('\n'));
        });
      assert.match(result.stdout, /PASS: reviewed closure letter, large text, preserved artwork and history, no preference access/);
    } finally {
      assert.equal(dirname(resolve(directory)), resolve(tmpdir()));
      assert.ok(basename(directory).startsWith('oneclick-approval-announcement-preview-'));
      await rm(directory, { recursive: true, force: true });
    }
  });

const probe = String.raw`
using BrowserThumbnailPrototype;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class Program
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    private static string RenderDigest(UpdateFeaturePreview preview)
    {
        Check(preview.Size == new Size(532, 299), "Native announcement artwork changed its established canvas size.");
        using var bitmap = new Bitmap(preview.Width, preview.Height, PixelFormat.Format32bppArgb);
        preview.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[Math.Abs(data.Stride) * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            Check(bytes.Where((value, index) => index % 4 != 3 && value < 240).Count() > 10_000,
                "The native announcement artwork rendered blank or almost empty.");
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        finally { bitmap.UnlockBits(data); }
    }

    [STAThread]
    private static void Main()
    {
        using var current = new UpdateFeaturePreview();
        using var nationwide = new UpdateFeaturePreview("1.4.9");
        using var jeonbuk = new UpdateFeaturePreview("1.4.8");
        using var approval = new UpdateFeaturePreview("1.4.6");
        using var chrome = new UpdateFeaturePreview("1.4.3");
        using var reports = new UpdateFeaturePreview("1.4.0");
        Check(current.AccessibleName == "전국 교데통 내부승인 알림"
            && current.AccessibleRole == AccessibleRole.Graphic && !current.TabStop,
            "The default illustration does not describe the new approval announcement.");
        foreach (var explanation in new[] { "시험운영", "소속 교육청", "교데통 알림 받기", "받은 승인 요청", "열려 있는 교데통 탭", "내부승인 → 처리", "보낸 요청의 처리 결과", "내부승인 → 요청" })
            Check(current.AccessibleDescription.Contains(explanation, StringComparison.Ordinal),
                "The current artwork omits an expected approval route: " + explanation);
        Check(jeonbuk.AccessibleName == "전북 교데통 내부승인 알림" && approval.AccessibleName == "결재 알림을 더 편하게 확인하세요",
            "An earlier illustration lost its name.");
        foreach (var explanation in new[] { "에듀파인", "나이스", "한 줄", "모두 확인", "기본으로 꺼져", "기본은 기존 에듀파인 바로가기" })
            Check(approval.AccessibleDescription.Contains(explanation, StringComparison.Ordinal),
                "The artwork omits a key user-facing behavior: " + explanation);
        Check(chrome.AccessibleName == "크롬 또는 엣지로 로그인하고 연결하기"
            && reports.AccessibleName == "교외체험학습 보고서 미상신 알림",
            "An explicitly selected prior illustration now describes new content.");
        var currentDigest = RenderDigest(current);
        Check(currentDigest == RenderDigest(nationwide), "Default artwork does not render the latest release illustration.");
        Check(new[] { currentDigest, RenderDigest(jeonbuk), RenderDigest(approval), RenderDigest(chrome), RenderDigest(reports) }.Distinct().Count() == 5,
            "New artwork replaced an earlier illustration or versions no longer select distinct content.");

        using var announcement = new UpdateAnnouncementForm { Opacity = 0, ShowInTaskbar = false };
        announcement.Show();
        var controls = Descendants(announcement).ToArray();
        var letter = controls.OfType<PictureBox>().Single();
        var reader = controls.OfType<RichTextBox>().Single();
        var footer = controls.OfType<FlowLayoutPanel>().Single();
        Check(announcement.Text == "원클릭업무포털 서비스 종료 안내" && letter.Visible && !reader.Visible
            && letter.SizeMode == PictureBoxSizeMode.Zoom && letter.Image?.Size == new Size(2048, 3072)
            && letter.AccessibleDescription == UpdateAnnouncement.FullText,
            "Expected the approved full closure letter directly at startup.");
        // WinForms only docks visible controls. Check each page while it is displayed,
        // including after a resize on a compact desktop and after switching back.
        void CheckLayout(Control page)
        {
            var client = announcement.ClientRectangle;
            Check(page.Visible && footer.Visible && page.Width > 0 && page.Height > 0
                && client.Contains(page.Bounds) && client.Contains(footer.Bounds)
                && !page.Bounds.IntersectsWith(footer.Bounds)
                && page.Top == 0 && page.Bottom == footer.Top && footer.Bottom == client.Bottom,
                $"Clipped page or footer: client={client}, {page.GetType().Name}={page.Bounds}, footer={footer.Bounds}");
            Check(footer.Controls.Cast<Control>().All(c => !c.Visible || footer.ClientRectangle.Contains(c.Bounds)),
                $"A button is clipped in the notice footer: {footer.ClientRectangle}");
        }
        var toggle = controls.OfType<Button>().Single(button => button.Text == "큰 글씨");
        foreach (var size in new[] { announcement.ClientSize, new Size(600, 625) })
        {
            announcement.ClientSize = size;
            CheckLayout(letter);
            toggle.PerformClick();
            Check(reader.Visible && reader.ReadOnly && !letter.Visible
                && reader.Text.ReplaceLineEndings() == UpdateAnnouncement.FullText && toggle.Text == "그림 보기",
                "The large text view does not match the closure notice.");
            CheckLayout(reader);
            toggle.PerformClick();
            Check(letter.Visible && !reader.Visible, "The letter cannot be restored after reading the text.");
            CheckLayout(letter);
        }
        announcement.Hide();
        Check(controls.OfType<Button>().Any(button => button.Text == "설정 열기")
            && controls.OfType<Button>().Any(button => button.Text == "이전 업데이트 보기"),
            "The announcement lost settings access or the preserved release-history action.");
        announcement.DoNotShowAgain = true;
        Check(announcement.DoNotShowAgain && AppPreferences.Reads == 0 && AppPreferences.Writes == 0,
            "Constructing or editing a preview directly changed saved acknowledgement settings.");
        using var noSettings = new UpdateAnnouncementForm(showSettingsButton: false);
        Check(!Descendants(noSettings).OfType<Button>().Any(button => button.Text == "설정 열기"),
            "The established no-settings preview mode gained an action it should hide.");

        using var history = new UpdateHistoryForm();
        _ = history.Handle;
        var historyControls = Descendants(history).ToArray();
        var versions = historyControls.OfType<ListBox>().Single();
        var details = historyControls.OfType<RichTextBox>().Single();
        Check(versions.Items.Count == 34 && versions.SelectedIndex == 0
            && ((UpdateRelease)versions.SelectedItem!).Version == "1.4.9",
            "Service closure changed the release history or hid the most recent feature release.");
        versions.SelectedIndex = 1;
        Check(((UpdateRelease)versions.SelectedItem!).Version == "1.4.8"
            && details.Text.Contains("전북 교데통 내부승인 알림", StringComparison.Ordinal),
            "The previous regional release is missing.");
        versions.SelectedIndex = 0;
        Check(details.Text.Contains("v1.4.9", StringComparison.Ordinal)
            && details.Text.Contains(UpdateHistory.Current.Title, StringComparison.Ordinal)
            && UpdateHistory.Current.Changes.All(change => details.Text.Contains(change, StringComparison.Ordinal)),
            "The current announcement's full change details are not available from the real history window.");
        versions.SelectedIndex = 3;
        Check(((UpdateRelease)versions.SelectedItem!).Version == "1.4.3"
            && details.Text.Contains("이제 크롬에서도 사용할 수 있어요", StringComparison.Ordinal),
            "The browser-choice announcement is missing from the history window.");
        versions.SelectedIndex = 4;
        Check(((UpdateRelease)versions.SelectedItem!).Version == "1.4.0"
            && details.Text.Contains("미상신 보고서를 알려드려요", StringComparison.Ordinal),
            "Selecting the earlier report release no longer renders its content.");
        Check(!announcement.Visible && !noSettings.Visible && !history.Visible
            && AppPreferences.Reads == 0 && AppPreferences.Writes == 0 && AppLogger.Errors == 0,
            "The preview test showed a window, read or wrote user preferences, or swallowed a rendering error.");
        Console.WriteLine("PASS: reviewed closure letter, large text, preserved artwork and history, no preference access");
    }
}

namespace BrowserThumbnailPrototype
{
    internal static class AppPreferences
    {
        public static int Reads;
        public static int Writes;
        public static string? GetLastAcknowledgedUpdateVersion() { Reads++; return null; }
        public static void SetLastAcknowledgedUpdateVersion(string? value) { Writes++; }
    }
    internal static class AppLogger
    {
        public static int Errors;
        public static void Error(string category, string message, Exception error) => Errors++;
    }
}
`;
