using System.Threading;
using System.Threading.Tasks;

namespace JcStack.Attendance.Settlement;

/// <summary>互斥封账与发起重算，避免一个读到「无活跃 Run/无排队重排」的同时另一个把作业排上队。</summary>
public interface ISettlementLock
{
    /// <summary>尝试获取一把事务级锁，被占用时立即返回 false 而不等待。锁随当前事务提交或回滚自动释放，不需要显式释放；
    /// 调用方必须处在事务性 UOW 内，否则锁不会正确释放。</summary>
    /// <remarks>持锁的是整个发起重算 / 封账事务（含整期排班生成），可能长过数据库命令超时；排队等待只会在超时后变成 500。</remarks>
    Task<bool> TryAcquireAsync(CancellationToken cancellationToken = default);
}
