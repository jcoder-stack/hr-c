using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Schedule;
using Shouldly;
using Volo.Abp;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Policy;

public class HolidayCalendarAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IHolidayCalendarAppService _service;
    private readonly IAttendanceGroupRepository _groupRepository;
    public HolidayCalendarAppService_Tests()
    {
        _service = GetRequiredService<IHolidayCalendarAppService>();
        _groupRepository = GetRequiredService<IAttendanceGroupRepository>();
    }

    [Fact]
    public async Task Should_Replace_Entries_And_Reject_Duplicate_Active_Calendar()
    {
        var cal = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "DEFAULT", Year = 2026, Name = "2026" });
        var updated = await _service.ReplaceEntriesAsync(cal.Id, new ReplaceHolidayEntriesDto
        {
            Entries = { new() { Date = new DateOnly(2026, 5, 1), Type = HolidayEntryType.Public, Description = "劳动节" } }
        });
        updated.Entries.Count.ShouldBe(1);
        var ex = await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "DEFAULT", Year = 2026, Name = "dup" }));
        ex.Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarCodeYearAlreadyExists);
    }

    [Fact]
    public async Task SetDefault_Moves_The_Flag_Within_The_Year_Clearing_Inactive_Holders_And_Rejects_An_Inactive_Calendar()
    {
        var a = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "A", Year = 2026, Name = "A" });
        var b = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "B", Year = 2026, Name = "B" });
        await _service.SetDefaultAsync(a.Id);
        await _service.SetDefaultAsync(b.Id);
        (await _service.GetAsync(a.Id)).IsDefault.ShouldBeFalse();
        (await _service.GetAsync(b.Id)).IsDefault.ShouldBeTrue();

        // 默认日历被停用后，那一年照样能另设默认
        await _service.UpdateAsync(b.Id, new CreateUpdateHolidayCalendarDto { Code = "B", Year = 2026, Name = "B", IsActive = false });
        (await Should.ThrowAsync<BusinessException>(() => _service.SetDefaultAsync(b.Id))).Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarInactive);
        var c = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "C", Year = 2026, Name = "C" });
        await _service.SetDefaultAsync(c.Id);
        (await _service.GetAsync(b.Id)).IsDefault.ShouldBeFalse();
        (await _service.GetAsync(c.Id)).IsDefault.ShouldBeTrue();

        // 迁移之外的存量脏数据：停用了却还标着默认。设新默认时要一并清掉，不能只清启用中的那本
        await SetColumnsAsync(a.Id, isActive: false, isDefault: true);
        var d = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "D", Year = 2026, Name = "D" });
        await _service.SetDefaultAsync(d.Id);
        (await _service.GetAsync(a.Id)).IsDefault.ShouldBeFalse();
        (await _service.GetAsync(d.Id)).IsDefault.ShouldBeTrue();
    }

    private Task SetColumnsAsync(Guid id, bool isActive, bool isDefault)
        => ExecuteSqlAsync(
            "UPDATE \"" + AttendanceDbProperties.DbTablePrefix + "HolidayCalendars\" SET \"IsActive\" = {0}, \"IsDefault\" = {1} WHERE \"Id\" = {2}",
            isActive, isDefault, id);

    private Task ExecuteSqlAsync(string sql, params object[] parameters)
        => WithUnitOfWorkAsync(async () =>
        {
            var db = (DbContext)await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync();
            await db.Database.ExecuteSqlRawAsync(sql, parameters);
        });

    /// <summary>时钟冻结在 2026-01-15，地平线 3 个月：改条目只重排改动的那天，换默认日历重排日历年度与重排上界夹住的区间。</summary>
    [Fact]
    public async Task ReplaceEntries_Enqueues_The_Changed_Date_And_SetDefault_The_Clipped_Calendar_Year()
    {
        var cal = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "DEFAULT", Year = 2026, Name = "2026" });
        var date = new DateOnly(2026, 3, 1);

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await _service.ReplaceEntriesAsync(cal.Id, new ReplaceHolidayEntriesDto
        {
            Entries = { new() { Date = date, Type = HolidayEntryType.WorkdayCompensation, Description = "调休" } }
        });
        await _service.SetDefaultAsync(cal.Id);

        capture.Captured.Cast<RegenerateScheduleArgs>().Select(a => (a.EmployeeIds, a.From, a.To)).ShouldBe(
        [
            (null, date, date),
            (null, new DateOnly(2026, 1, 15), new DateOnly(2026, 4, 15)),
        ]);
    }

    [Fact]
    public async Task Changes_That_Cannot_Alter_Any_Schedule_Do_Not_Enqueue()
    {
        // 没有活跃考勤组引用这个 code，也不是默认日历，新建、改名都不改变任何一天的排班
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            var solo = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "NEW-SOLO", Year = 2026, Name = "2026", IsActive = true });
            await _service.UpdateAsync(solo.Id, new CreateUpdateHolidayCalendarDto { Code = solo.Code, Year = solo.Year, Name = "renamed", IsActive = true });
            capture.Captured.ShouldBeEmpty();
        }

        var far = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "FAR", Year = 2030, Name = "2030" });
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await _service.ReplaceEntriesAsync(far.Id, new ReplaceHolidayEntriesDto
            {
                Entries = { new() { Date = new DateOnly(2030, 5, 1), Type = HolidayEntryType.Public } }
            });
            capture.Captured.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Changes_That_Alter_A_Years_Holidays_Enqueue_Regeneration_For_That_Year()
    {
        async Task ShouldEnqueue2026Async(Func<Task> change)
        {
            using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
            await change();
            capture.Captured.Cast<RegenerateScheduleArgs>().ShouldContain(a => a.From.Year == 2026);
        }

        // 考勤组按 code 引用日历，建它引用的这个 code 的日历、启用被引用的日历，都会立刻改变当年排班
        await SeedActiveGroupReferencingCodeAsync("REF-B");
        await ShouldEnqueue2026Async(() => _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "REF-B", Year = 2026, Name = "2026", IsActive = true }));
        var inactive = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "REF-A", Year = 2026, Name = "REF-A", IsActive = false });
        await SeedActiveGroupReferencingCodeAsync("REF-A");
        await ShouldEnqueue2026Async(() => _service.UpdateAsync(inactive.Id, new CreateUpdateHolidayCalendarDto { Code = inactive.Code, Year = inactive.Year, Name = inactive.Name, IsActive = true }));

        // 日历本身不知道谁引用了自己，停用一律按「那一年的假期口径变了」处理
        var solo = await SeedActiveCalendarNobodyReferencesAsync(2026, "SOLO2");
        await ShouldEnqueue2026Async(() => _service.UpdateAsync(solo.Id, new CreateUpdateHolidayCalendarDto { Code = solo.Code, Year = solo.Year, Name = solo.Name, IsActive = false }));

        // 没有自己日历的考勤组按默认日历兜底，删除默认日历即使没有 code 直接引用它也会改变那些组的排班
        var fallback = await SeedActiveCalendarNobodyReferencesAsync(2026, "DEF-A");
        await _service.SetDefaultAsync(fallback.Id);
        await ShouldEnqueue2026Async(() => _service.DeleteAsync(fallback.Id));
        await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => _service.GetAsync(fallback.Id));
    }

    [Fact]
    public async Task Delete_Deactivate_And_Recode_Are_Refused_While_An_Active_Group_References_The_Calendar()
    {
        var calendar = await SeedActiveCalendarReferencedByAGroupAsync(2026, "GUARD-A");

        (await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(calendar.Id))).Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarInUse);
        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(calendar.Id, new CreateUpdateHolidayCalendarDto
        {
            Code = calendar.Code, Year = calendar.Year, Name = calendar.Name, IsActive = false,
        }))).Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarInUse);
        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(calendar.Id, new CreateUpdateHolidayCalendarDto
        {
            Code = "GUARD-A2", Year = calendar.Year, Name = calendar.Name, IsActive = true,
        }))).Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarInUse);
    }

    [Fact]
    public async Task Inactive_Calendars_Can_Be_Deleted_Even_While_Groups_Name_Them_Or_Fall_Back_To_Them()
    {
        var named = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "GUARD-D", Year = 2026, Name = "GUARD-D", IsActive = false });
        await SeedActiveGroupReferencingCodeAsync("GUARD-D");
        var formerDefault = await SeedActiveCalendarNobodyReferencesAsync(2026, "DEF-OFF");
        await _service.SetDefaultAsync(formerDefault.Id);
        await _service.UpdateAsync(formerDefault.Id, new CreateUpdateHolidayCalendarDto { Code = formerDefault.Code, Year = formerDefault.Year, Name = formerDefault.Name, IsActive = false });
        await SeedActiveGroupAsync("FALLBACK-OFF", calendarCode: null);

        await _service.DeleteAsync(named.Id);
        await _service.DeleteAsync(formerDefault.Id);

        await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => _service.GetAsync(named.Id));
        await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => _service.GetAsync(formerDefault.Id));
    }

    [Fact]
    public async Task The_Default_Calendar_Cannot_Be_Deactivated_Or_Deleted_But_Can_Be_Recoded_While_Groups_Fall_Back_To_It()
    {
        var calendar = await SeedActiveCalendarNobodyReferencesAsync(2026, "DEF-FB");
        await _service.SetDefaultAsync(calendar.Id);
        await SeedActiveGroupAsync("FALLBACK-GRP", calendarCode: null);

        foreach (var attempt in new Func<Task>[]
        {
            () => _service.DeleteAsync(calendar.Id),
            () => _service.UpdateAsync(calendar.Id, new CreateUpdateHolidayCalendarDto { Code = calendar.Code, Year = calendar.Year, Name = calendar.Name, IsActive = false })
        })
        {
            var ex = await Should.ThrowAsync<BusinessException>(attempt);
            ex.Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarDefaultInUse);
            ex.Data["Year"].ShouldBe(2026);
            ex.Data["Count"].ShouldBe(1);
        }

        var updated = await _service.UpdateAsync(calendar.Id, new CreateUpdateHolidayCalendarDto { Code = "DEF-FB2", Year = calendar.Year, Name = calendar.Name, IsActive = true });
        updated.Code.ShouldBe("DEF-FB2");
    }

    /// <summary>组已从下月起改用别的日历，只有覆盖过去日子的旧版本还引用这本：旧版本的日子重排、重算照样读它。</summary>
    [Fact]
    public async Task A_Calendar_Referenced_Only_By_An_Earlier_Version_Is_Guarded_And_Counted_In_The_Impact()
    {
        var calendar = await SeedActiveCalendarNobodyReferencesAsync(2026, "OLD-VER");
        var group = await SeedActiveGroupAsync("OLD-VER-GRP", "OLD-VER");
        await SwitchCalendarFromAsync(group, new DateOnly(2026, 2, 1), "NEW-VER");
        await SeedCalculatedDaysAsync((AttendanceTestData.EmployeeAId, group, PastSunday));

        (await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(calendar.Id))).Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarInUse);
        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(calendar.Id, new CreateUpdateHolidayCalendarDto
        {
            Code = calendar.Code, Year = calendar.Year, Name = calendar.Name, IsActive = false,
        }))).Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarInUse);
        (await _service.GetReplaceEntriesImpactAsync(calendar.Id, MakePastSundayAWorkday())).Days.ShouldBe(1);
    }

    private Task SwitchCalendarFromAsync(Guid groupId, DateOnly effectiveFrom, string calendarCode)
        => WithUnitOfWorkAsync(async () =>
        {
            var group = await _groupRepository.GetAsync(groupId);
            await GetRequiredService<PolicyVersionManager>().SaveGroupRulesAsync(group, effectiveFrom, group.CurrentRules() with { HolidayCalendarCode = calendarCode });
            await _groupRepository.UpdateAsync(group);
        });

    private async Task<HolidayCalendarDto> SeedActiveCalendarReferencedByAGroupAsync(int year, string code)
    {
        var calendar = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = code, Year = year, Name = code, IsActive = true });
        await SeedActiveGroupReferencingCodeAsync(code);
        return calendar;
    }

    private Task<HolidayCalendarDto> SeedActiveCalendarNobodyReferencesAsync(int year, string code)
        => _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = code, Year = year, Name = code, IsActive = true });

    private Task SeedActiveGroupReferencingCodeAsync(string code) => SeedActiveGroupAsync(code + "-GRP", code);

    /// <summary>直接经仓储插入考勤组：绕开应用服务对「日历必须已存在」的校验，模拟「组引用某 code，但那 code 还没有日历」的场景。</summary>
    private async Task<Guid> SeedActiveGroupAsync(string code, string? calendarCode)
    {
        var pattern = WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });
        var rules = new[]
        {
            new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 0, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 0, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 0, RoundingMode.Down, null),
        };
        var group = new AttendanceGroup(Guid.NewGuid(), null, code, code, pattern, rules);
        group.SetHolidayCalendarCode(calendarCode);
        await _groupRepository.InsertAsync(group, autoSave: true);
        return group.Id;
    }

    /// <summary>时钟冻结在 2026-01-15；2026-01-11 是已经过去的周日。</summary>
    private static readonly DateOnly PastSunday = new(2026, 1, 11);

    private static ReplaceHolidayEntriesDto MakePastSundayAWorkday(bool recalculateAfterSave = false) => new()
    {
        Entries = { new() { Date = PastSunday, Type = HolidayEntryType.WorkdayCompensation, Description = "调休上班" } },
        RecalculateAfterSave = recalculateAfterSave
    };

    /// <summary>默认日历覆盖两类组：显式绑定它 code 的，和没绑日历、按默认日历兜底的；绑别的 code 的组、类型没变的日子都不计入。</summary>
    [Fact]
    public async Task Entries_Impact_Of_The_Default_Calendar_Counts_Its_Groups_And_Fallback_Groups_On_The_Changed_Dates()
    {
        var calendar = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "IMP-DEF", Year = 2026, Name = "IMP-DEF" });
        await _service.SetDefaultAsync(calendar.Id);
        var bound = await SeedActiveGroupAsync("IMP-BOUND", "IMP-DEF");
        var fallback = await SeedActiveGroupAsync("IMP-FALLBACK", null);
        var other = await SeedActiveGroupAsync("IMP-OTHER", "IMP-OTHER-CAL");
        var employeeC = Guid.NewGuid();
        await SeedCalculatedDaysAsync(
            (AttendanceTestData.EmployeeAId, bound, PastSunday),
            (AttendanceTestData.EmployeeAId, bound, PastSunday.AddDays(1)),
            (AttendanceTestData.EmployeeBId, fallback, PastSunday),
            (employeeC, other, PastSunday));

        var impact = await _service.GetReplaceEntriesImpactAsync(calendar.Id, MakePastSundayAWorkday());

        impact.ChangedFields.ShouldBe(["HolidayEntries"]);
        impact.Days.ShouldBe(2);
        impact.Employees.ShouldBe(2);
        impact.From.ShouldBe(PastSunday);
        impact.To.ShouldBe(PastSunday);
    }

    [Fact]
    public async Task Entries_Impact_Leaves_Out_Fallback_Groups_For_A_Non_Default_Calendar_And_Is_Empty_When_Inactive_Or_Only_Descriptions_Change()
    {
        var nonDefault = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "IMP-ND", Year = 2026, Name = "IMP-ND" });
        var bound = await SeedActiveGroupAsync("IMP-ND-BOUND", "IMP-ND");
        var fallback = await SeedActiveGroupAsync("IMP-ND-FALLBACK", null);
        var inactive = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "IMP-OFF", Year = 2026, Name = "IMP-OFF", IsActive = false });
        var inactiveBound = await SeedActiveGroupAsync("IMP-OFF-BOUND", "IMP-OFF");
        var described = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "IMP-DESC", Year = 2026, Name = "IMP-DESC" });
        var describedBound = await SeedActiveGroupAsync("IMP-DESC-BOUND", "IMP-DESC");
        await _service.ReplaceEntriesAsync(described.Id, MakePastSundayAWorkday());
        await SeedCalculatedDaysAsync(
            (AttendanceTestData.EmployeeAId, bound, PastSunday),
            (AttendanceTestData.EmployeeBId, fallback, PastSunday),
            (Guid.NewGuid(), inactiveBound, PastSunday),
            (Guid.NewGuid(), describedBound, PastSunday));

        var impact = await _service.GetReplaceEntriesImpactAsync(nonDefault.Id, MakePastSundayAWorkday());
        impact.Days.ShouldBe(1);
        impact.Employees.ShouldBe(1);

        (await _service.GetReplaceEntriesImpactAsync(inactive.Id, MakePastSundayAWorkday())).Days.ShouldBe(0);

        var descriptionOnly = MakePastSundayAWorkday();
        descriptionOnly.Entries[0].Description = "改个说明";
        var unchanged = await _service.GetReplaceEntriesImpactAsync(described.Id, descriptionOnly);
        unchanged.ChangedFields.ShouldBeEmpty();
        unchanged.Days.ShouldBe(0);
    }

    [Fact]
    public async Task Replacing_Entries_Recalculates_Only_With_The_Flag()
    {
        var calendar = await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "RC", Year = 2026, Name = "RC" });
        var bound = await SeedActiveGroupAsync("RC-BOUND", "RC");
        await SeedCalculatedDaysAsync((AttendanceTestData.EmployeeAId, bound, PastSunday));
        var runs = GetRequiredService<IRecalculationRunRepository>();

        await _service.ReplaceEntriesAsync(calendar.Id, MakePastSundayAWorkday());
        (await runs.GetPagedListAsync(0, 10)).ShouldBeEmpty();

        var holiday = MakePastSundayAWorkday(recalculateAfterSave: true);
        holiday.Entries[0].Type = HolidayEntryType.Public;
        var updated = await _service.ReplaceEntriesAsync(calendar.Id, holiday);

        updated.RecalculationSkipped.ShouldBeEmpty();
        var run = (await runs.GetPagedListAsync(0, 10)).ShouldHaveSingleItem();
        run.DateFrom.ShouldBe(PastSunday);
        run.DateTo.ShouldBe(PastSunday);
    }

    private async Task SeedCalculatedDaysAsync(params (Guid EmployeeId, Guid GroupId, DateOnly Date)[] days)
    {
        var repository = GetRequiredService<IAttendanceDayRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            foreach (var (employeeId, groupId, date) in days)
                await repository.InsertAsync(CalculatedDay(employeeId, groupId, date));
        });
    }

    private static AttendanceDay CalculatedDay(Guid employeeId, Guid groupId, DateOnly date)
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, employeeId, date);
        var t = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var segment = new SegmentOutcome(0, t, t.AddHours(9), t, t.AddHours(9), t, t.AddHours(9), 540, 0, 0, 0, 0, 0, AttendanceIssueFlags.None);
        day.Apply(new DayResult(new DayFigures(540, 0, 0, 0, 0, 0, 0, 540, 2, AttendanceIssueFlags.None), new[] { segment }, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()),
            1, DayKind.ScheduledWorkday, groupId, null, null, null, t);
        return day;
    }

    [Fact]
    public async Task Keyword_Matches_The_Calendar_Code_Or_Name()
    {
        await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "CN", Year = 2026, Name = "中国大陆" });
        await _service.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "HK", Year = 2026, Name = "香港" });

        (await _service.GetListAsync(new GetHolidayCalendarListInput { Filter = "香港" })).Items.ShouldHaveSingleItem().Code.ShouldBe("HK");
        (await _service.GetListAsync(new GetHolidayCalendarListInput { Filter = "CN" })).Items.ShouldHaveSingleItem().Name.ShouldBe("中国大陆");
    }
}
