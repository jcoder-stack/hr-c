using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Sync;

namespace JcStack.Attendance.Settlement;

/// <summary>企微没有日报的旷工日测试共用的造数，没有用例。</summary>
public abstract class WeComNoRecordTestBase : PeriodTestBase
{
    protected static readonly Guid A = AttendanceTestData.EmployeeAId;
    protected static readonly Guid B = AttendanceTestData.EmployeeBId;
    protected static readonly DateOnly Mon = new(2025, 12, 1);
    protected static readonly DateOnly Tue = new(2025, 12, 2);
    protected static readonly DateOnly Wed = new(2025, 12, 3);

    protected Task DayAsync(Guid employeeId, DateOnly date, int absent, int punches, Guid? groupId = null, DayKind kind = DayKind.ScheduledWorkday) => WithUnitOfWorkAsync(() =>
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, employeeId, date);
        var flags = absent > 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None;
        day.Apply(new DayResult(new DayFigures(480 - absent, 0, 0, 0, 0, 0, absent, 480, punches, flags), Array.Empty<SegmentOutcome>(), Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()),
            1, kind, groupId, null, null, null, DateTime.UtcNow);
        return GetRequiredService<IAttendanceDayRepository>().InsertAsync(day);
    });

    protected Task ObserveAsync(Guid employeeId, DateOnly date, string rule = "规则甲", long? ruleId = 1) => WithUnitOfWorkAsync(()
        => GetRequiredService<IEmployeeRuleObservationRepository>().InsertAsync(new EmployeeRuleObservation(Guid.NewGuid(), null, Guid.NewGuid(), employeeId, date, rule, ruleId)));

    protected Task<AttendanceCorrection> CorrectAsync(DateOnly date, CorrectionPayload payload) => WithUnitOfWorkAsync(()
        => GetRequiredService<ICorrectionRepository>().InsertAsync(new AttendanceCorrection(Guid.NewGuid(), null, B, date, date, payload, "测试用纠正原因说明")));

    protected Task PresentAsync(Guid employeeId, string account, bool missing = false) => WithUnitOfWorkAsync(async () =>
    {
        var employees = GetRequiredService<IEmployeeRepository>();
        var employee = (await employees.GetListByIdsAsync(new[] { employeeId }, includeDetails: true)).Single();
        employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        await employees.UpdateAsync(employee);
        var presence = new WeComMemberPresence(Guid.NewGuid(), null, account, DateTime.UtcNow);
        if (missing) presence.Missing(DateTime.UtcNow);
        await GetRequiredService<IWeComMemberPresenceRepository>().InsertAsync(presence);
    });

    /// <summary>A 三天都有日报；B 周一、周二旷工且没有日报，周三正常。</summary>
    protected async Task SeedAsync()
    {
        await PresentAsync(B, "wecom-b");
        foreach (var date in new[] { Mon, Tue, Wed })
        {
            await ObserveAsync(A, date);
            await DayAsync(A, date, 0, 2);
        }
        await DayAsync(B, Mon, 480, 0);
        await DayAsync(B, Tue, 480, 0);
        await DayAsync(B, Wed, 0, 2);
        await ObserveAsync(B, Wed);
    }

    protected async Task<Guid> PersonAsync(string name, string? account, bool missing = false)
    {
        var id = Guid.NewGuid();
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().InsertAsync(new Employee(id, null, name)));
        if (account != null) await PresentAsync(id, account, missing);
        return id;
    }
}
