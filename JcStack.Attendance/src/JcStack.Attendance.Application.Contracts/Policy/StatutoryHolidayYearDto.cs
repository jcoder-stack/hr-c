using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Policy;

[Serializable]
public class StatutoryHolidayYearDto
{
    public int Year { get; set; }
    /// <summary>法域（如 zh-CN），来自租户设置而非界面语言。</summary>
    public string? Region { get; set; }
    public string? SourceName { get; set; }
    /// <summary>最近一次成功取数的时刻；从未成功过时为空。</summary>
    public DateTime? FetchedAtUtc { get; set; }
    /// <summary>公告是否已发布。取数成功但零条（次年安排通常等到 11–12 月）时为 false，
    /// 与「已经全部预填过」是两回事。</summary>
    public bool Published { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    /// <summary>最近一次取数失败的原因；有值时 <see cref="Entries"/> 可能是上一次成功取到的旧数据。</summary>
    public string? LastError { get; set; }
    /// <summary>本法域是否有可用的数据源。没有时只能读缓存，预填要说得出原因。</summary>
    public bool FeedConfigured { get; set; }
    public List<HolidayEntryDto> Entries { get; set; } = new();
}
