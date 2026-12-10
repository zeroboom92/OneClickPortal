import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { execFile } from 'node:child_process';

const run = promisify(execFile);
const root = fileURLToPath(new URL('../', import.meta.url));
const xml = value => value.replaceAll('&', '&amp;').replaceAll('"', '&quot;');

test('education data notifications detect changes independently and persist generic, readable history',
  { timeout: 120_000 }, async () => {
    const directory = await mkdtemp(join(tmpdir(), 'oneclick-education-data-notifications-'));
    try {
      const project = join(directory, 'Probe.csproj');
      const sources = ['NotificationCenter.cs', 'NotificationCenterForm.cs', 'EducationOffice.cs'];
      await writeFile(project, `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
        <OutputType>Exe</OutputType><TargetFramework>net8.0-windows</TargetFramework><UseWindowsForms>true</UseWindowsForms>
        <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup>
        ${sources.map(name => `<Compile Include="${xml(resolve(root, name))}" Link="${name}" />`).join('')}
        </ItemGroup></Project>`);
      await writeFile(join(directory, 'Program.cs'), probe);
      const { stdout } = await run('dotnet', ['run', '--project', project, '--configuration', 'Release',
        '--', join(directory, 'history.json')], { timeout: 95_000 }).catch(error => {
        throw new Error([error.message, error.stdout, error.stderr].join('\n'));
      });
      assert.match(stdout, /PASS: education data approvals/);
    } finally {
      assert.equal(dirname(resolve(directory)), resolve(tmpdir()));
      assert.ok(basename(directory).startsWith('oneclick-education-data-notifications-'));
      await rm(directory, { recursive: true, force: true });
    }
  });

const probe = String.raw`
using BrowserThumbnailPrototype;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;

internal static class Program
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [STAThread]
    static void Main(string[] args)
    {
        var path = args.Single();
        string oldId = Guid.NewGuid().ToString("N");
        File.WriteAllText(path, JsonSerializer.Serialize(new {
            Version = 1, Entries = new[] { new { Id = oldId, Kind = 5, CreatedAt = DateTimeOffset.Now, IsRead = true, ItemCount = 2 } }
        }));
        var center = new NotificationCenter(path);
        Check(center.Entries.Single() is { Kind: NotificationKind.NiceApproval, ItemCount: 2 }, "legacy store");
        const string scope = "PRIVATE-account-school-conditions", a = "RAW-request-A", b = "RAW-request-B";
        const string outgoing = "RAW-outgoing", second = "RAW-second";
        var pending = new EducationDataApprovalResult(outgoing, "대기");
        var approved = pending with { Status = "승인" };
        var rejected = pending with { Status = "반려" };
        int notifications = 0;
        center.Changed += (_, _) => notifications++;
        IReadOnlyList<PortalNotification> Observe(IReadOnlyList<string>? req, IReadOnlyList<EducationDataApprovalResult>? res) =>
            center.ObserveEducationDataApprovals(scope, req, res, officeCode: "jbe");

        Check(Observe(null, null).Count == 0 && Observe([a], null).Count == 0, "initial request baseline");
        Check(Observe(null, [pending]).Count == 0 && notifications == 0, "independent initial result baseline");
        var first = Observe([b, b], [approved, approved]);
        Check(first.Count == 2 && notifications == 1, "simultaneous independent changes");
        Check(first.Single(x => x.Kind == NotificationKind.EducationDataRequest).ItemCount == 1, "same-count replacement");
        Check(first.Single(x => x.Kind == NotificationKind.EducationDataResult).ItemCount == 1, "one result change per ID");
        Check(Observe([b], [approved]).Count == 0 && Observe([], []).Count == 0
            && Observe([a, b], [approved]).Count == 0, "stable, disappearing and reappearing records");
        Check(Observe(["new-but-partial", ""], [approved, rejected]).Count == 0, "invalid snapshots");
        Check(Observe(null, [pending with { Status = "unverified" }]).Count == 0, "unknown status");
        Check(Observe(["new-but-partial"], [rejected]).Count == 2, "invalid data must not change baselines");
        Check(Observe(null, [approved]).Single().Kind == NotificationKind.EducationDataResult, "result can recur");
        var recalled = approved with { Status = "회수" };
        Check(Observe(null, [recalled]).Single().Kind == NotificationKind.EducationDataResult
            && Observe(null, [recalled]).Count == 0, "recall is distinct from approval and alerts once");
        Check(Observe(null, [new(second, "대기")]).Count == 0, "new outgoing request still pending");
        Check(Observe(null, [new(second, "승인"), new("arrived-decided", "반려")]).Single().ItemCount == 2,
            "two decisions between observations");
        Check(Observe(["another-request"], [rejected, approved]).Single().Kind == NotificationKind.EducationDataRequest,
            "an ambiguous result screen cannot hide a valid new request");
        Check(center.ObserveEducationDataApprovals("other-account", ["another-request"], [rejected], officeCode: "jbe").Count == 0,
            "account baseline isolation");
        Check(center.ObserveEducationDataApprovals(" ", ["bad"], [pending], officeCode: "jbe").Count == 0, "invalid scope");
        Check(center.ObserveEducationDataApprovals(scope, [a], [pending], officeCode: "gbe").Count == 0, "regional baseline");
        var gyeongbuk = center.ObserveEducationDataApprovals(scope, [a, b], [approved], officeCode: "gbe");
        Check(gyeongbuk.Count == 2 && gyeongbuk.All(e => e.EducationOfficeCode == "gbe"), "independent regional changes");

        using var form = new NotificationCenterForm(center);
        var list = (ListBox)typeof(NotificationCenterForm).GetField("_list", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        Check(list.Items.Cast<object>().Any(x => x.ToString()!.Contains("교데통 내부승인 새 요청")), "request label");
        Check(list.Items.Cast<object>().Any(x => x.ToString()!.Contains("경북 교데통 내부승인 새 요청")), "regional label");
        Check(list.Items.Cast<object>().Any(x => x.ToString()!.Contains("교데통 내부승인 처리 결과 변경")), "result label");
        int unread = center.UnreadCount;
        typeof(NotificationCenterForm).GetMethod("OpenEntry", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [0]);
        Check(center.UnreadCount == unread - 1, "single click mark read");
        center.MarkAllRead();
        var disk = File.ReadAllText(path);
        Check(!disk.Contains("PRIVATE") && !disk.Contains("RAW-") && !disk.Contains("new-but-partial"), "raw source on disk");
        var restored = new NotificationCenter(path);
        Check(restored.Entries.Count(e => e.EducationOfficeCode == "gbe") == 2, "regional history after restart");
        var legacyPath = path + ".legacy";
        File.WriteAllText(legacyPath, JsonSerializer.Serialize(new {
            Version = 1, Entries = new[] { new { Id = oldId, Kind = 6, CreatedAt = DateTimeOffset.Now, IsRead = false, ItemCount = 1 } }
        }));
        Check(new NotificationCenter(legacyPath).Entries.Single().EducationOfficeCode == "jbe", "pre-regional history belongs to Jeonbuk");
        Check(restored.UnreadCount == 0 && restored.Entries.Count == center.Entries.Count &&
            restored.Entries.Any(x => x.Id == oldId), "preserve mark read and historical kinds");
        Check(restored.ObserveEducationDataApprovals(scope, [b], [rejected], officeCode: "jbe").Count == 0, "fresh baseline on restart");
        center.ObserveCount(NotificationKind.Approval, 1, scope);
        center.ResetEducationDataObservations();
        Check(Observe([a, "new-session"], [rejected]).Count == 0 &&
            center.ObserveCount(NotificationKind.Approval, 2, scope).Count == 1, "reset only education data");
        center.ResetObservations();
        Check(Observe(["new-user"], [pending]).Count == 0, "reset all baselines");
        Console.WriteLine("PASS: education data approvals");
    }
}
namespace BrowserThumbnailPrototype
{
    internal static class AppLogger { public static void Info(string area, string message) {} }
}
`;
