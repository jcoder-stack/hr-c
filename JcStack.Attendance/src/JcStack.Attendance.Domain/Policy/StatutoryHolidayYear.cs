using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;

namespace JcStack.Attendance.Policy;

/// <summary>某一年某个法域的法定放假安排，从外部数据源取来后缓存于此。
///
/// 宿主级、不分租户：法定节假日全国统一，按租户各存一份只会得到相同的内容，
/// 还会把对外部免费数据源的请求乘以租户数。
///
/// 它是**取数结果**，不是生效的配置——写进哪一本日历、要不要按公司口径调整，
/// 仍由 HR 在维护日历页决定（见 <see cref="HolidayCalendar"/>）。</summary>
public class StatutoryHolidayYear : FullAuditedAggregateRoot<Guid>
{
    public virtual int Year { get; private set; }
    /// <summary>这份安排属于哪个法域（如 <c>zh-CN</c>），来自租户设置而非界面语言。一年一法域一行。</summary>
    public virtual string Region { get; private set; } = null!;
    public virtual string SourceName { get; private set; } = null!;
    /// <summary>最近一次成功取数的时刻；从未成功过时为空。</summary>
    public virtual DateTime? FetchedAtUtc { get; private set; }
    /// <summary>公告是否已发布。取数成功但一条都没有（次年安排通常要等到 11–12 月）时为 false——
    /// 这与「已经全部预填过」是两回事，界面上必须说成两句话。</summary>
    public virtual bool Published { get; private set; }
    public virtual DateTime? LastAttemptAtUtc { get; private set; }
    /// <summary>最近一次取数失败的原因，成功后清空。失败留痕是为了让「拉不到」说得出话，
    /// 而不是安静地退回一张空日历。</summary>
    public virtual string? LastError { get; private set; }

    private readonly List<HolidayEntry> _entries = new();
    public virtual IReadOnlyList<HolidayEntry> Entries => _entries.AsReadOnly();

    protected StatutoryHolidayYear() { }

    public StatutoryHolidayYear(Guid id, int year, string region, string sourceName) : base(id)
    {
        Year = Check.Range(year, nameof(year), 2000, 2100);
        Region = Check.NotNullOrWhiteSpace(region, nameof(region), AttendanceConsts.MaxCodeLength);
        SourceName = Check.NotNullOrWhiteSpace(sourceName, nameof(sourceName), AttendanceConsts.MaxCodeLength);
    }

    /// <summary>记下一次成功的取数。条目为空即公告未发布，同样是一个确定的答案，照常记录。</summary>
    public virtual StatutoryHolidayYear Succeed(DateTime nowUtc, string sourceName, IEnumerable<HolidayEntry> entries)
    {
        SourceName = Check.NotNullOrWhiteSpace(sourceName, nameof(sourceName), AttendanceConsts.MaxCodeLength);
        _entries.Clear();
        foreach (var entry in entries.Where(e => e.Date.Year == Year).OrderBy(e => e.Date))
            _entries.Add(entry);
        Published = _entries.Count > 0;
        FetchedAtUtc = nowUtc;
        LastAttemptAtUtc = nowUtc;
        LastError = null;
        return this;
    }

    /// <summary>放假日（法定或调休放假）与调休上班日都有，才算一份完整的年度安排。
    /// 自动填充只采用完整的：只有放假没有补班的多半是数据源只更新了一半，自动写进去会把补班日排成休息日，
    /// 而填过的日历之后不会再被自动改。手工预填仍以 <see cref="Published"/> 为准，由 HR 在网格上复核。</summary>
    public virtual bool HasCompleteArrangement()
        => _entries.Any(e => e.Type is HolidayEntryType.Public or HolidayEntryType.RestCompensation)
           && _entries.Any(e => e.Type == HolidayEntryType.WorkdayCompensation);

    /// <summary>记下一次失败，**保留上次取到的条目**——出网临时不通时，旧数据比没有数据有用。</summary>
    public virtual StatutoryHolidayYear Fail(DateTime nowUtc, string error)
    {
        LastAttemptAtUtc = nowUtc;
        LastError = Check.NotNullOrWhiteSpace(error, nameof(error))[..Math.Min(error.Length, AttendanceConsts.MaxFailureMessageLength)];
        return this;
    }
}
