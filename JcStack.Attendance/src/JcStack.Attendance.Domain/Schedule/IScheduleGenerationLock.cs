using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace JcStack.Attendance.Schedule;

/// <summary>串行化对同一批员工的排班生成，让「读现有排班行」到「写入并提交」之间不会被另一次生成插队。</summary>
public interface IScheduleGenerationLock
{
    /// <summary>逐个员工获取事务级锁，被占用时等待到持有者的事务结束。锁随当前事务提交或回滚自动释放；
    /// 调用方必须处在事务性 UOW 内。</summary>
    Task AcquireAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default);
}
