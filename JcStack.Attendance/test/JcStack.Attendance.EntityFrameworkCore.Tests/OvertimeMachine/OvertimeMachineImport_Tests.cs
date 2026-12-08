using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Settlement;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Content;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineImport_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly From = new(2026, 11, 1), To = new(2026, 11, 30);
    private readonly IImportAppService _imports;
    private readonly IImportBatchRepository _batches;
    private readonly IOvertimeMachinePersonRepository _people;
    private readonly IOvertimeMachinePunchRepository _punches;

    public OvertimeMachineImport_Tests()
    {
        _imports = GetRequiredService<IImportAppService>();
        _batches = GetRequiredService<IImportBatchRepository>();
        _people = GetRequiredService<IOvertimeMachinePersonRepository>();
        _punches = GetRequiredService<IOvertimeMachinePunchRepository>();
    }

    internal sealed record Person(string No, string Name, params (int Day, string Times)[] Cards);

    /// <summary>一份加班机版式的表：区间整月，每人三行（人、日号、时刻）。</summary>
    internal static MemoryStream Workbook(params Person[] people)
    {
        var rows = new List<string[]> { new[] { "考勤日期：2026-11-01～2026-11-30" } };
        foreach (var p in people)
        {
            rows.Add(new[] { "工号：", p.No, "姓名：", p.Name, "部门：", "车间" });
            rows.Add(Enumerable.Range(1, 30).Select(d => d.ToString()).ToArray());
            rows.Add(Enumerable.Range(1, 30).Select(d => string.Join("\n", p.Cards.Where(c => c.Day == d).Select(c => c.Times))).ToArray());
        }
        var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, rows.Select(r => Enumerable.Range(0, 30).ToDictionary(i => $"c{i}", i => i < r.Length ? r[i] : "")).ToList(), printHeader: false);
        stream.Position = 0;
        return stream;
    }

    private Task<ImportBatchDto> ImportAsync(Stream file, bool dryRun = false, string fileName = "加班机.xlsx", ImportKind kind = ImportKind.OvertimeMachine)
        => _imports.ImportAsync(new ImportFileInput { Kind = kind, DryRun = dryRun, File = new RemoteStreamContent(file, fileName) });

    private Task<ImportBatchDto> ImportAsync(params Person[] people) => ImportAsync(Workbook(people));

    private Task<List<OvertimeMachinePerson>> PeopleAsync() => WithUnitOfWorkAsync(() => _people.GetListAsync(null));

    private Task<long> CardCountAsync() => WithUnitOfWorkAsync(() => _punches.GetCountAsync());

    private static List<ImportBatchRowDto> Unmatched(ImportBatchDto batch)
        => batch.Rows.Where(r => r.RowNo > 0 && r.Outcome == ImportRowOutcome.Warning).ToList();

    [Fact]
    public async Task Dry_run_writes_nothing()
    {
        var batch = await ImportAsync(Workbook(
            new Person("1001", "张三", (3, "20:30\n22:00"), (4, "21:00")), new Person("1002", "王五", (3, "20:40")), new Person("1003", "赵六")), dryRun: true);

        batch.Status.ShouldBe(ImportBatchStatus.Imported);
        (batch.TotalRows, batch.Created, batch.Skipped).ShouldBe((4, 4, 0));
        (batch.DataFrom, batch.DataTo).ShouldBe((From, To));
        Unmatched(batch).ShouldHaveSingleItem().Message.ShouldContain("王五");
        // 人数只算有卡的人
        batch.Rows.Single(r => r.RowNo == 0).Message.ShouldContain("2 人");
        (await PeopleAsync()).ShouldBeEmpty();
        (await CardCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Reimport_adds_only_new_cards()
    {
        var first = await ImportAsync(new Person("1001", "张三", (3, "20:30\n22:00")));
        var second = await ImportAsync(new Person("1001", "张三", (3, "20:30\n22:00\n22:00"), (4, "21:00")));

        (second.Created, second.Skipped).ShouldBe((1, 3));
        second.Skips.ToDictionary(s => s.Reason, s => s.Count).ShouldBe(new Dictionary<ImportSkipReason, int>
        {
            [ImportSkipReason.NoChange] = 2,
            [ImportSkipReason.DuplicateMinute] = 1
        }, ignoreOrder: true);
        var person = (await PeopleAsync()).ShouldHaveSingleItem();
        var cards = await WithUnitOfWorkAsync(() => _punches.GetListAsync(new[] { person.Id }, From, To));
        cards.Select(c => (c.Date.Day, c.MinuteOfDay, c.ImportBatchId)).ShouldBe(new[]
        {
            (3, 1230, first.Id), (3, 1320, first.Id), (4, 1260, second.Id)
        });
    }

    [Fact]
    public async Task Assigns_exact_single_name_match_only()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<Directory.IEmployeeRepository>();
            await employees.InsertAsync(new Directory.Employee(Guid.NewGuid(), null, "同名"));
            await employees.InsertAsync(new Directory.Employee(Guid.NewGuid(), null, "同名"));
        });

        var batch = await ImportAsync(new Person("1001", "张三", (3, "20:30")), new Person("1002", "张三三", (3, "20:40")),
            new Person("1003", "同名", (3, "20:50")), new Person("1004", "无卡"));

        (await PeopleAsync()).Select(p => (p.MachineNo, p.EmployeeId)).ShouldBe(new[]
        {
            ("1001", (Guid?)AttendanceTestData.EmployeeAId), ("1002", null), ("1003", null)
        });
        var warnings = Unmatched(batch);
        warnings.Count.ShouldBe(2);
        warnings.ShouldContain(w => w.Message.Contains("张三三"));
        warnings.ShouldContain(w => w.Message.Contains("同名"));
    }

    [Fact]
    public async Task Reimport_keeps_manual_assignments_and_clears()
    {
        await ImportAsync(new Person("1001", "张三", (3, "20:30")), new Person("1002", "李四", (3, "20:30")));
        await WithUnitOfWorkAsync(async () =>
        {
            foreach (var person in await _people.GetListAsync(null))
            {
                person.AssignEmployee(person.MachineNo == "1001" ? AttendanceTestData.EmployeeBId : null);
                await _people.UpdateAsync(person);
            }
        });

        var batch = await ImportAsync(new Person("1001", "张三", (4, "20:30")), new Person("1002", "李四", (4, "20:30")));

        (await PeopleAsync()).Select(p => p.EmployeeId).ShouldBe(new Guid?[] { AttendanceTestData.EmployeeBId, null });
        Unmatched(batch).ShouldHaveSingleItem().Message.ShouldContain("李四");
    }

    [Fact]
    public async Task Reimport_assigns_a_known_person_once_the_employee_exists()
    {
        await ImportAsync(new Person("1001", "新人", (3, "20:30")));
        var employeeId = Guid.NewGuid();
        await WithUnitOfWorkAsync(() => GetRequiredService<Directory.IEmployeeRepository>().InsertAsync(new Directory.Employee(employeeId, null, "新人")));

        var preview = await ImportAsync(Workbook(new Person("1001", "新人", (3, "20:30"))), dryRun: true);
        Unmatched(preview).ShouldBeEmpty();
        (await PeopleAsync()).ShouldHaveSingleItem().EmployeeId.ShouldBeNull();

        Unmatched(await ImportAsync(new Person("1001", "新人", (3, "20:30")))).ShouldBeEmpty();
        (await PeopleAsync()).ShouldHaveSingleItem().EmployeeId.ShouldBe(employeeId);
    }

    [Fact]
    public async Task Unreadable_file_is_rejected_whole()
    {
        var bad = await ImportAsync(Workbook(new Person("1001", "张三", (3, "20:30")), new Person("1002", "李四", (3, "25:99"))));
        bad.Status.ShouldBe(ImportBatchStatus.Failed);
        bad.FailureMessage.ShouldNotBeNull().ShouldContain("25:99");

        (await ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes("not a workbook")))).Status.ShouldBe(ImportBatchStatus.Failed);
        // 没有工号或姓名超长的人存不下：预览就要拒绝，不能到确认时才失败
        (await ImportAsync(Workbook(new Person("", "张三", (3, "20:30"))), dryRun: true)).Status.ShouldBe(ImportBatchStatus.Failed);
        (await ImportAsync(Workbook(new Person("1001", new string('甲', AttendanceConsts.MaxNameLength + 1), (3, "20:30"))), dryRun: true)).Status.ShouldBe(ImportBatchStatus.Failed);

        (await PeopleAsync()).ShouldBeEmpty();
        (await CardCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Only_this_kind_accepts_legacy_xls()
    {
        (await ImportAsync(Workbook(new Person("1001", "张三", (3, "20:30"))), fileName: "加班机.xls")).Status.ShouldBe(ImportBatchStatus.Imported);

        foreach (var (fileName, kind) in new[] { ("加班机.csv", ImportKind.OvertimeMachine), ("打卡.xls", ImportKind.Punch) })
            (await Should.ThrowAsync<BusinessException>(() => ImportAsync(Workbook(), fileName: fileName, kind: kind))).Code.ShouldBe(AttendanceErrorCodes.ImportFileFormatInvalid);
    }

    [Fact]
    public async Task Bulk_import_in_progress_does_not_block()
    {
        var tasks = GetRequiredService<IBulkImportTaskRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var task = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, null, Array.Empty<string>(), startImmediately: true);
            task.CompletePreview(Array.Empty<BulkImportBlocker>());
            task.Status.ShouldBe(BulkImportStatus.Importing);
            await tasks.InsertAsync(task);
        });

        (await ImportAsync(new Person("1001", "张三", (3, "20:30")))).Status.ShouldBe(ImportBatchStatus.Imported);
    }

    [Fact]
    public async Task Only_latest_batch_can_be_rolled_back()
    {
        var first = await ImportAsync(new Person("1001", "张三", (3, "20:30\n22:00")));
        var second = await ImportAsync(new Person("1001", "张三", (3, "20:30\n22:00"), (4, "21:00")), new Person("1002", "王五", (4, "21:00")));

        (await Should.ThrowAsync<BusinessException>(() => _imports.RollbackAsync(first.Id))).Code.ShouldBe(AttendanceErrorCodes.ImportBatchSuperseded);
        (await _imports.GetAsync(first.Id)).SupersededByBatchId.ShouldBe(second.Id);

        (await _imports.RollbackAsync(second.Id)).Status.ShouldBe(ImportBatchStatus.RolledBack);

        (await CardCountAsync()).ShouldBe(2);
        (await PeopleAsync()).Count.ShouldBe(2);
        (await _imports.RollbackAsync(first.Id)).Status.ShouldBe(ImportBatchStatus.RolledBack);
        (await CardCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Closed_period_does_not_block()
    {
        var periods = GetRequiredService<IAttendancePeriodRepository>();
        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-11", From, To);
        period.Close(null, GetRequiredService<IClock>().Now.AddDays(1), 480);
        await WithUnitOfWorkAsync(() => periods.InsertAsync(period));

        var batch = await ImportAsync(new Person("1001", "张三", (3, "20:30")));
        batch.Created.ShouldBe(1);
        (await CardCountAsync()).ShouldBe(1);

        (await _imports.RollbackAsync(batch.Id)).Status.ShouldBe(ImportBatchStatus.RolledBack);
        (await CardCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Import_does_not_mark_period_outdated()
    {
        var records = GetRequiredService<IPunchRecordRepository>();
        var punchesBefore = await WithUnitOfWorkAsync(() => records.GetCountAsync());
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>()
            .InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, "2026-11", From, To)));
        var before = await WithUnitOfWorkAsync(() => _batches.GetLastChangedAtAsync(From, To));

        var batch = await ImportAsync(new Person("1001", "张三", (3, "20:30")));

        (await CardCountAsync()).ShouldBe(1);
        (await WithUnitOfWorkAsync(() => _batches.GetLastChangedAtAsync(From, To))).ShouldBe(before);
        (await WithUnitOfWorkAsync(() => records.GetCountAsync())).ShouldBe(punchesBefore);
        (await GetRequiredService<IPeriodAppService>().GetAsync("2026-11")).ImportCoverage.ShouldNotContain(c => c.Kind == ImportKind.OvertimeMachine);

        await _imports.RollbackAsync(batch.Id);
        (await WithUnitOfWorkAsync(() => _batches.GetLastChangedAtAsync(From, To))).ShouldBe(before);
    }
}
