using System;
using Volo.Abp.Timing;

namespace JcStack.Attendance.EntityFrameworkCore;

/// <summary>测试时钟：日期冻结在构造时的值以避免用例随真实日期漂移，但每次读取 Now 都前进 1 毫秒，使同一用例内先后创建的记录仍有单调递增的 CreationTime。</summary>
public class FixedTestClock : IClock
{
    private DateTime _now;
    private readonly object _gate = new();

    public FixedTestClock(DateTime now) => _now = now;

    /// <summary>每次读取前进 1 毫秒：日期保持冻结（用例按日期断言），但 CreationTime 等审计时间戳单调递增，排序类用例才有确定结果。</summary>
    public DateTime Now
    {
        get
        {
            lock (_gate)
            {
                _now = _now.AddMilliseconds(1);
                return _now;
            }
        }
    }

    public DateTimeKind Kind => DateTimeKind.Utc;
    public bool SupportsMultipleTimezone => false;
    public DateTime Normalize(DateTime dateTime) => dateTime;
    public DateTime ConvertToUserTime(DateTime utcDateTime) => utcDateTime;
    public DateTimeOffset ConvertToUserTime(DateTimeOffset dateTimeOffset) => dateTimeOffset;
    public DateTime ConvertToUtc(DateTime dateTime) => dateTime;
}
