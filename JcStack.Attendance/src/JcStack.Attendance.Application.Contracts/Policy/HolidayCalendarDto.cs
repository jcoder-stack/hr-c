using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Serializable]
public class HolidayCalendarDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public string Code { get; set; } = null!;
    public int Year { get; set; }
    public string Name { get; set; } = null!;
    public bool IsActive { get; set; }
    public bool IsDefault { get; set; }
    public List<HolidayEntryDto> Entries { get; set; } = new();
    /// <summary>业务上明确排除的日期。</summary>
    public List<DateOnly> Exclusions { get; set; } = new();

    /// <summary>只读。该年国家放假安排已发布，且其中有这本默认日历既没有条目、也没有排除记录的日期（即预填会补入的日期）：
    /// 自动填充不会动已改过的日历，只提醒 HR 去预填里核对。只读缓存算出，不触发对外取数。</summary>
    public bool StatutoryNotAdopted { get; set; }

    /// <summary>本次保存后没能排上重算的周期；为空表示没有要重算的，或全部排上了。</summary>
    public List<SkippedPeriodDto> RecalculationSkipped { get; set; } = new();
}
