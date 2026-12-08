using System.Threading;
using System.Threading.Tasks;

namespace JcStack.Attendance.Import;

/// <summary>串行化同一租户的批量导入任务创建，让「查有无未结束任务」与「插入新任务」之间不会被另一个请求插队。</summary>
public interface IBulkImportCreationLock
{
    /// <summary>获取当前租户的事务级锁，被占用时等待到持有者的事务结束。锁随当前事务提交或回滚自动释放，不需要显式释放；
    /// 调用方必须处在事务性 UOW 内，否则锁不会正确释放。</summary>
    Task AcquireAsync(CancellationToken cancellationToken = default);
}
