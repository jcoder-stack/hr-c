using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Sync;

/// <summary>按单号取企微审批单；企微临时出错时同一张单先退避重试，仍不行才抛 WeComRequestFailed 让整次同步失败。</summary>
public class WeComApprovalFetcher : ITransientDependency
{
    /// <summary>系统繁忙（-1）与频率限制（45009、45011、45033）：单子其实还在，不能当作「查不到」。</summary>
    private static readonly HashSet<int> TransientErrCodes = new() { -1, 45009, 45011, 45033 };

    private static readonly TimeSpan[] RetryDelays = { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10) };

    private readonly IWeComClient _client;
    private readonly IWeComRetryDelay _delay;

    public WeComApprovalFetcher(IWeComClient client, IWeComRetryDelay delay)
    {
        _client = client;
        _delay = delay;
    }

    /// <summary>返回单子或企微明确的「查不到」；临时性错误重试用尽后抛出，当成查不到会误报提醒、漏掉新单。</summary>
    public virtual async Task<WeComApprovalLookup> GetAsync(WeComConnection connection, string spNo, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            var lookup = await _client.GetApprovalAsync(connection, spNo, cancellationToken);
            if (lookup.Approval is not null || !TransientErrCodes.Contains(lookup.ErrCode)) return lookup;
            if (attempt == RetryDelays.Length)
                throw new BusinessException(AttendanceErrorCodes.WeComRequestFailed)
                    .WithData("Detail", $"oa/getapprovaldetail {lookup.ErrCode} {lookup.ErrMsg}");
            await _delay.DelayAsync(RetryDelays[attempt], cancellationToken);
        }
    }
}

/// <summary>企微重试前的等待；单独抽出来，测试里换掉就不必真等。</summary>
public interface IWeComRetryDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public class WeComRetryDelay : IWeComRetryDelay, ITransientDependency
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}
