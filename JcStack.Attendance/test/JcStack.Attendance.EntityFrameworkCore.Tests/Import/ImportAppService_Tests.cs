using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Content;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class ImportAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IImportAppService _service;
    private readonly IPunchRecordRepository _punches;
    private readonly IEmployeeRepository _employees;
    private readonly IEmployeeRuleSpanRepository _ruleSpans;
    private readonly IImportBatchRepository _batches;

    public ImportAppService_Tests()
    {
        _service = GetRequiredService<IImportAppService>();
        _punches = GetRequiredService<IPunchRecordRepository>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _ruleSpans = GetRequiredService<IEmployeeRuleSpanRepository>();
        _batches = GetRequiredService<IImportBatchRepository>();
    }

    protected static ImportFileInput Input(string fixture, ImportKind kind, bool dryRun = false)
        => new() { Kind = kind, DryRun = dryRun, File = new RemoteStreamContent(File.OpenRead(FixturePaths.WeCom(fixture)), fixture, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet") };

    private Task<ImportBatchDto> UploadAsync(ImportKind kind, string fixture, bool dryRun = false)
        => _service.ImportAsync(Input(fixture, kind, dryRun));

    [Fact]
    public async Task Roster_Then_Termination_Builds_And_Retires_Employees()
    {
        var roster = await UploadAsync(ImportKind.Roster, "roster.xlsx");
        roster.Created.ShouldBe(4);
        (await WithUnitOfWorkAsync(() => _batches.GetAsync(roster.Id))).CanRollback.ShouldBeFalse();

        var termination = await UploadAsync(ImportKind.Termination, "termination.xlsx");
        termination.Updated.ShouldBe(1);   // u002

        var u002 = await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u002"));
        u002!.Status.ShouldBe(EmployeeStatus.Left);
    }

    [Fact]
    public async Task Should_Import_Punches_And_Persist_Counts_Without_Success_Rows()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        var dto = await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch));

        dto.Status.ShouldBe(ImportBatchStatus.Imported);
        dto.TotalRows.ShouldBe(22); dto.Created.ShouldBe(15); dto.Skipped.ShouldBe(7); dto.Failed.ShouldBe(0);
        dto.DataFrom.ShouldBe(new DateOnly(2026, 8, 3)); dto.DataTo.ShouldBe(new DateOnly(2026, 8, 5));
        dto.Rows.Count.ShouldBe(2);   // 「无考勤组分配」+「规则名不认识」（未建任何考勤组，3 人规则名都对不上）；员工已在花名册中，不再建档
        dto.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message.Contains("无考勤组分配") && r.Message.Contains("3"));
        dto.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message.Contains("企微规则名") && r.Message.Contains("3"));
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(15);
        var u001 = await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u001"));
        u001!.ExternalGroupName.ShouldBe("考勤组2");

        // 一个不说原因的跳过数没法判断该不该担心：真实数据里 24140 行跳过 5245，其中 4637 是已批准的请假
        dto.Skips.Sum(x => x.Count).ShouldBe(dto.Skipped);
        dto.Skips.ToDictionary(x => x.Reason, x => x.Count).ShouldBe(new Dictionary<ImportSkipReason, int>
        {
            [ImportSkipReason.LeaveNoPunchRequired] = 4,
            [ImportSkipReason.MissingPunch] = 2,
            [ImportSkipReason.DuplicateMinute] = 1
        });

        var again = await _service.GetAsync(dto.Id);
        again.Created.ShouldBe(15);
    }

    private async Task<Guid> SeedAttendanceGroupAsync(string name)
    {
        var shifts = GetRequiredService<IShiftAppService>();
        var groups = GetRequiredService<IAttendanceGroupAppService>();
        var shift = await shifts.CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "S", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = name, MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        // 企微规则名按规则对应表对应到组，组名本身不参与
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>()
            .InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, name, group.Id, new DateOnly(2026, 1, 1), null)));
        return group.Id;
    }

    /// <summary>punch.xlsx 里 u001 的所属规则 08-03 是「考勤组1」、08-04 起换成「考勤组2」，而系统只给他配了一条指向「考勤组1」的无止期分配。</summary>
    private async Task<Guid> SeedRuleSwitchSubjectAsync()
    {
        var employee = new Employee(Guid.NewGuid(), null, "u001");
        employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, "u001");
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(employee, autoSave: true));

        var firstGroupId = await SeedAttendanceGroupAsync("考勤组1");
        await SeedAttendanceGroupAsync("考勤组2");
        await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = employee.Id, AttendanceGroupId = firstGroupId, EffectiveDate = new DateOnly(2026, 8, 1)
        });
        return employee.Id;
    }

    [Fact]
    public async Task Should_Warn_When_The_Rule_Switch_Has_No_Matching_Assignment_And_Record_Rule_Spans_Only_On_A_Real_Run()
    {
        var employeeId = await SeedRuleSwitchSubjectAsync();

        var dry = await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch, dryRun: true));
        dry.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("企微所属规则与系统分配的考勤组不一致"));
        (await WithUnitOfWorkAsync(() => _ruleSpans.GetListByEmployeeAsync(employeeId))).ShouldBeEmpty();

        var dto = await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch));

        var warning = dto.Rows.Single(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("企微所属规则与系统分配的考勤组不一致"));
        warning.Message.ShouldContain("u001");
        var spans = await WithUnitOfWorkAsync(() => _ruleSpans.GetListByEmployeeAsync(employeeId));
        spans.OrderBy(s => s.DateFrom).Select(s => (s.RuleName, s.DateFrom, s.DateTo)).ShouldBe(new[]
        {
            ("考勤组1", new DateOnly(2026, 8, 3), new DateOnly(2026, 8, 3)),
            ("考勤组2", new DateOnly(2026, 8, 4), new DateOnly(2026, 8, 5))
        });
    }

    [Fact]
    public async Task Should_Report_Unknown_Rule_Names_In_Punch_Import()
    {
        // punch.xlsx 里 u001「考勤组2」、u002「大小周考勤」、u003「一车间晚班」；只登记后两个规则，让 u001 保持未登记——同一批次里对得上的员工不应出现在汇总中
        await SeedAttendanceGroupAsync("大小周考勤");
        await SeedAttendanceGroupAsync("一车间晚班");
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");

        var dto = await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch));

        var warning = dto.Rows.Single(r => r.Outcome == ImportRowOutcome.Warning && r.Message.Contains("企微规则名"));
        warning.Message.ShouldContain("u001");
        warning.Message.ShouldNotContain("u002");
        warning.Message.ShouldNotContain("u003");
    }

    [Fact]
    public async Task Should_Reject_Oversized_Upload_Even_Without_A_ContentLength()
    {
        // 没有 ContentLength 的场景（如分块上传）也要能拦下超限文件，不能依赖预检
        var input = new ImportFileInput
        {
            Kind = ImportKind.Punch,
            File = new RemoteStreamContent(new OversizedStream(AttendanceConsts.MaxImportFileBytes + 1), "big.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
        };

        (await Should.ThrowAsync<BusinessException>(() => _service.ImportAsync(input))).Code.ShouldBe(AttendanceErrorCodes.ImportFileTooLarge);
    }

    /// <summary>不预先分配内存的定长零字节流，用于验证超限判定发生在读取过程中而非读完整个文件之后。</summary>
    private sealed class OversizedStream(long length) : Stream
    {
        private long _remaining = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0) return 0;
            var n = (int)Math.Min(count, _remaining);
            Array.Clear(buffer, offset, n);
            _remaining -= n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken cancellationToken)
            => Task.FromResult(Read(buffer, offset, count));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Should_Mark_Batch_Failed_When_File_Does_Not_Match_Kind()
    {
        var dto = await _service.ImportAsync(Input("leave.xlsx", ImportKind.Punch));

        dto.Status.ShouldBe(ImportBatchStatus.Failed);
        dto.FailureMessage!.ShouldContain("打卡详情");        // 期望的 sheet
        dto.FailureMessage!.ShouldContain("假勤管理-请假");    // 实际的 sheet
        dto.TotalRows.ShouldBe(0);
    }

    [Fact]
    public async Task Should_Report_Only_Failed_Rows_For_Leave_Import()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002");
        var dto = await _service.ImportAsync(Input("leave.xlsx", ImportKind.Leave));

        dto.Created.ShouldBe(4); dto.Skipped.ShouldBe(1); dto.Failed.ShouldBe(3);
        dto.Rows.Where(r => r.Outcome == ImportRowOutcome.Failed).Select(r => r.ExternalRecordId).OrderBy(x => x)
            .ShouldBe(new[] { "202608010001", "202608010005", "202608010007" });
        dto.Rows.Count(r => r.Outcome == ImportRowOutcome.Warning).ShouldBe(2);   // 账号未绑定员工（u004）+ 涉及员工均无考勤组分配
        dto.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message.Contains("无考勤组分配"));
        dto.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message.Contains("未绑定员工") && r.Message.Contains("u004"));
        dto.Rows.Count.ShouldBe(5);
    }

    [Fact]
    public async Task Should_Rollback_Created_Records_Once()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        var dto = await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch));
        var rolled = await _service.RollbackAsync(dto.Id);

        rolled.Status.ShouldBe(ImportBatchStatus.RolledBack);
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(0);
        (await Should.ThrowAsync<BusinessException>(() => _service.RollbackAsync(dto.Id))).Code.ShouldBe(AttendanceErrorCodes.ImportBatchNotRollbackable);

        var dry = await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch, dryRun: true));
        (await Should.ThrowAsync<BusinessException>(() => _service.RollbackAsync(dry.Id))).Code.ShouldBe(AttendanceErrorCodes.ImportBatchNotRollbackable);
    }

    [Fact]
    public async Task Should_Refuse_Rollback_When_The_Batch_Range_Falls_In_A_Closed_Period()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        var dto = await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch));   // fixture 覆盖 08-03..08-05

        var periods = GetRequiredService<IAttendancePeriodRepository>();
        var aug = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        aug.Close(null, GetRequiredService<Volo.Abp.Timing.IClock>().Now.AddMinutes(1), 480);   // 先导入后封账：本批记录进了快照
        await WithUnitOfWorkAsync(() => periods.InsertAsync(aug));

        (await Should.ThrowAsync<BusinessException>(() => _service.RollbackAsync(dto.Id))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
        (await _service.GetAsync(dto.Id)).Status.ShouldBe(ImportBatchStatus.Imported);
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(15);
    }

    [Fact]
    public async Task Should_Rollback_Makeup_Batch_Together_With_Generated_Punches()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch));
        var makeup = await _service.ImportAsync(Input("makeup.xlsx", ImportKind.Makeup));
        makeup.Created.ShouldBe(4);
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(17);   // 15 企微 + 2 补卡

        await _service.RollbackAsync(makeup.Id);

        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(15);
        (await WithUnitOfWorkAsync(() => GetRequiredService<IMakeupRequestRepository>().GetCountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task Should_Page_Batches_Newest_First_Without_Rows_And_Filter_By_Kind_Or_File_Name()
    {
        await _service.ImportAsync(Input("leave.xlsx", ImportKind.Leave));
        await _service.ImportAsync(Input("outing.xlsx", ImportKind.Outing));

        var page = await _service.GetListAsync(new GetImportBatchListInput { MaxResultCount = 10 });
        page.TotalCount.ShouldBe(2);
        page.Items[0].Kind.ShouldBe(ImportKind.Outing);
        page.Items.ShouldAllBe(b => b.Rows.Count == 0);

        (await _service.GetListAsync(new GetImportBatchListInput { Kind = ImportKind.Leave })).TotalCount.ShouldBe(1);

        var hit = await _service.GetListAsync(new GetImportBatchListInput { Filter = "outing" });
        hit.TotalCount.ShouldBe(1);
        hit.Items.ShouldHaveSingleItem().FileName.ShouldBe("outing.xlsx");
    }

    [Fact]
    public async Task List_DefaultsToUploadBatches_AndFiltersByOrigin()
    {
        var syncRunId = Guid.NewGuid();
        await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().InsertAsync(
            GetRequiredService<ImportBatchManager>().Create(ImportKind.Leave, "企微接口 请假", false, origin: ImportBatchOrigin.Sync, syncRunId: syncRunId)));
        await _service.ImportAsync(Input("leave.xlsx", ImportKind.Leave));

        (await _service.GetListAsync(new GetImportBatchListInput())).Items.ShouldHaveSingleItem().FileName.ShouldBe("leave.xlsx");
        (await _service.GetListAsync(new GetImportBatchListInput { Origin = ImportBatchOrigin.Sync })).Items.ShouldHaveSingleItem().SyncRunId.ShouldBe(syncRunId);
    }

    [Fact]
    public async Task Should_Skip_Rows_Inside_Closed_Period_And_Import_The_Rest()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        var periods = GetRequiredService<IAttendancePeriodRepository>();
        var aug = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 3));   // 只封到 08-03；fixture 08-04 起的实际打卡行应照常入库
        aug.Close(null, new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 480);
        await WithUnitOfWorkAsync(() => periods.InsertAsync(aug));

        var punch = await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch));
        punch.Skipped.ShouldBeGreaterThan(7); punch.Created.ShouldBeGreaterThan(0); punch.Created.ShouldBeLessThan(15);
        punch.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Skipped && r.Message.Contains("2026-08 已封账"));

        // leave.xlsx 最早一条落在 08-05，单独封这一天验证请假导入的守卫
        var earlyAug = new AttendancePeriod(Guid.NewGuid(), null, "AUG-05", new DateOnly(2026, 8, 5), new DateOnly(2026, 8, 5));
        earlyAug.Close(null, new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 480);
        await WithUnitOfWorkAsync(() => periods.InsertAsync(earlyAug));

        var leave = await _service.ImportAsync(Input("leave.xlsx", ImportKind.Leave));
        leave.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Skipped && r.Message.Contains("已封账"));
    }

    [Fact]
    public async Task Should_Skip_Makeup_Rows_And_Not_Generate_Punch_When_Period_Closed()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002");
        var periods = GetRequiredService<IAttendancePeriodRepository>();
        var aug = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        aug.Close(null, new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 480);
        await WithUnitOfWorkAsync(() => periods.InsertAsync(aug));

        var makeup = await _service.ImportAsync(Input("makeup.xlsx", ImportKind.Makeup));

        // 四条行都落在封账区间内 Skipped
        makeup.Created.ShouldBe(0);
        makeup.Skipped.ShouldBe(4);
        makeup.Rows.Where(r => r.Outcome == ImportRowOutcome.Skipped).ShouldAllBe(r => r.Message.Contains("已封账"));
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task Should_Return_A_Template_Whose_Header_Matches_The_Format_Columns()
    {
        var expected = ScheduleTemplateFormat.Columns;
        var sheetName = ScheduleTemplateFormat.Sheet;

        using var content = await _service.GetTemplateAsync(ImportKind.Schedule);
        using var stream = new MemoryStream();
        await content.GetStream().CopyToAsync(stream);

        MiniExcel.GetSheetNames(stream).ShouldBe(new[] { sheetName, ImportTemplateBuilder.GuideSheet });
        var sheet = new MiniExcelWeComFileReader().ReadSheet(stream, sheetName, expected);
        sheet.Columns.ShouldBe(expected);
    }

    [Fact]
    public async Task Importing_The_Template_Unchanged_Writes_No_Schedule()
    {
        using var content = await _service.GetTemplateAsync(ImportKind.Schedule);
        using var stream = new MemoryStream();
        await content.GetStream().CopyToAsync(stream);
        stream.Position = 0;

        var dto = await _service.ImportAsync(new ImportFileInput
        {
            Kind = ImportKind.Schedule,
            File = new RemoteStreamContent(stream, "schedule-template.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
        });

        dto.Created.ShouldBe(0);
        dto.Failed.ShouldBe(3);
    }

    [Fact]
    public async Task A_Single_File_Import_Is_Refused_Only_While_A_Bulk_Import_Is_Importing()
    {
        var tasks = GetRequiredService<IBulkImportTaskRepository>();
        var task = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, null, Array.Empty<string>(), false);
        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        await WithUnitOfWorkAsync(() => tasks.InsertAsync(task));
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");

        // 待确认的批量任务还没开始写，不拦单文件导入
        (await _service.ImportAsync(Input("punch.xlsx", ImportKind.Punch))).Status.ShouldBe(ImportBatchStatus.Imported);

        await WithUnitOfWorkAsync(async () =>
        {
            var loaded = await tasks.GetAsync(task.Id);
            loaded.Start(Array.Empty<BulkImportBlocker>());
            await tasks.UpdateAsync(loaded);
        });

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.ImportAsync(Input("leave.xlsx", ImportKind.Leave)));
        ex.Code.ShouldBe(AttendanceErrorCodes.BulkImportRunning);
    }
}
