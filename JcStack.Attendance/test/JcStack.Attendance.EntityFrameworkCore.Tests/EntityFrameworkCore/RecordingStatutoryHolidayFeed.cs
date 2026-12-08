using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.EntityFrameworkCore;

/// <summary>数据源替身：只记调用次数，永远返回「未发布」。用来断言只读路径没有对外取数。</summary>
public class RecordingStatutoryHolidayFeed : IStatutoryHolidayFeed, ISingletonDependency
{
    private int _calls;

    public string Region => "zh-CN";
    public string Name => "recording";
    public int Calls => _calls;

    public Task<IReadOnlyList<HolidayEntry>> GetAsync(int year, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult<IReadOnlyList<HolidayEntry>>([]);
    }
}
