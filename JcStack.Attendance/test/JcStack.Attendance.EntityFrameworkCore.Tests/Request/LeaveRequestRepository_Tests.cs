using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Request;

public class LeaveRequestRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly ILeaveRequestRepository _repository;
    public LeaveRequestRepository_Tests() => _repository = GetRequiredService<ILeaveRequestRepository>();

    [Fact]
    public async Task Should_Return_Requests_Intersecting_Range_And_Filter_By_Status()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            var a = new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "202608010001", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, new DateOnly(2026, 8, 10), new DateOnly(2026, 8, 12), DayPart.Morning, DayPart.Afternoon, null, null, "3天", 3m, DurationUnit.Days);
            var b = new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "202608010002", null)
                .SetDetails(LeaveType.Annual, null, RequestGranularity.HalfDay, new DateOnly(2026, 8, 20), new DateOnly(2026, 8, 20), DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days);
            b.Revoke();
            await _repository.InsertManyAsync(new[] { a, b });
        });

        var hit = await WithUnitOfWorkAsync(() => _repository.GetListAsync(AttendanceTestData.EmployeeAId, new DateOnly(2026, 8, 12), new DateOnly(2026, 8, 25), null));
        hit.Count.ShouldBe(2);   // 8/12 与 a 的末日相交，b 在区间内

        var approvedOnly = await WithUnitOfWorkAsync(() => _repository.GetListAsync(AttendanceTestData.EmployeeAId, new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31), ImportedRequestStatus.Approved));
        approvedOnly.ShouldHaveSingleItem().ExternalRecordId.ShouldBe("202608010001");

        var miss = await WithUnitOfWorkAsync(() => _repository.GetListAsync(AttendanceTestData.EmployeeAId, new DateOnly(2026, 8, 13), new DateOnly(2026, 8, 19), null));
        miss.ShouldBeEmpty();
    }

    [Fact]
    public async Task Recheck_candidates_are_open_wecom_requests_submitted_before_the_cutoff()
    {
        var cutoff = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        var early = cutoff.AddDays(-10);
        var syncFrom = new DateOnly(2026, 8, 1);
        LeaveRequest Leave(string spNo, Guid employeeId, DateOnly date, DateTime submitted, ImportedRequestStatus status = ImportedRequestStatus.Approved)
        {
            var leave = new LeaveRequest(Guid.NewGuid(), null, employeeId, spNo, null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, date, date, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days);
            leave.SetApprovalInfo(submitted, submitted, null, null);
            leave.SetStatus(status);
            return leave;
        }
        await WithUnitOfWorkAsync(async () =>
        {
            var a = AttendanceTestData.EmployeeAId;
            var corrected = Leave("corrected", a, new DateOnly(2026, 8, 10), early);
            corrected.LinkCorrection(Guid.NewGuid());
            await _repository.InsertManyAsync(new[]
            {
                Leave("approved", a, new DateOnly(2026, 8, 10), early),
                Leave("pending", a, new DateOnly(2026, 8, 10), early, ImportedRequestStatus.Pending),
                Leave("revoked", a, new DateOnly(2026, 8, 10), early, ImportedRequestStatus.Revoked),
                Leave("recent", a, new DateOnly(2026, 8, 10), cutoff),
                Leave("before-sync-from", a, new DateOnly(2026, 7, 31), early),
                Leave("other-employee", AttendanceTestData.EmployeeBId, new DateOnly(2026, 8, 10), early),
                corrected
            });
        });

        var all = await WithUnitOfWorkAsync(() => _repository.GetRecheckCandidatesAsync(cutoff, syncFrom));
        all.Select(r => r.ExternalRecordId).OrderBy(x => x).ShouldBe(new[] { "approved", "other-employee", "pending" });

        var onlyA = await WithUnitOfWorkAsync(() => _repository.GetRecheckCandidatesAsync(cutoff, syncFrom, new[] { AttendanceTestData.EmployeeAId }));
        onlyA.Select(r => r.ExternalRecordId).OrderBy(x => x).ShouldBe(new[] { "approved", "pending" });
    }
}
