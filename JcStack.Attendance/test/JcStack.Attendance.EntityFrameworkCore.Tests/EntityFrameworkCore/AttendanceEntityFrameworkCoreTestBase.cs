using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Timing;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Timing;

namespace JcStack.Attendance.EntityFrameworkCore;

public abstract class AttendanceEntityFrameworkCoreTestBase : AttendanceTestBase<AttendanceEntityFrameworkCoreTestModule>
{
    protected async Task<DateOnly> GetTodayAsync()
        => LocalTime.ToLocalDate(GetRequiredService<IClock>().Now, await GetRequiredService<ITenantTimeZoneProvider>().GetAsync());

    /// <summary>领域模型已不允许「离职却无离职日期」，存量库里的这种行只能绕过实体直接改列来造。</summary>
    protected Task MarkLeftWithoutLeaveDateAsync(Guid employeeId) => WithUnitOfWorkAsync(async () =>
    {
        var db = await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync();
        await db.Employees.Where(e => e.Id == employeeId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, EmployeeStatus.Left).SetProperty(e => e.LeaveDate, (DateOnly?)null));
    });
}
