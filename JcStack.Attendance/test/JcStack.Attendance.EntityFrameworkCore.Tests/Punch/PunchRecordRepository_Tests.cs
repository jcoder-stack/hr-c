using System;
using System.Threading.Tasks;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Punch;

public class PunchRecordRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IPunchRecordRepository _repository;
    public PunchRecordRepository_Tests() => _repository = GetRequiredService<IPunchRecordRepository>();

    [Fact]
    public async Task Should_Truncate_Existing_Minutes_To_Whole_Minute()
    {
        var t = new DateTime(2026, 8, 3, 10, 0, 37, DateTimeKind.Utc);
        await WithUnitOfWorkAsync(() => _repository.InsertAsync(new PunchRecord(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, t, PunchSource.WeCom, PunchKind.Normal, "zhangsan|2026-08-03 18:00", null, null)));

        var minutes = await WithUnitOfWorkAsync(() => _repository.GetExistingMinutesAsync(AttendanceTestData.EmployeeAId, t.Date, t.Date.AddDays(1)));

        minutes.ShouldContain(new DateTime(2026, 8, 3, 10, 0, 0, DateTimeKind.Utc));
        minutes.ShouldNotContain(t);
    }
}
