using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Localization;
using JcStack.Attendance.Settings;
using Microsoft.Extensions.Localization;
using Volo.Abp.Domain.Services;
using Volo.Abp.Localization;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Policy;

public enum AutoFillOutcome
{
    NotPublished,
    /// <summary>已发布但不完整（缺放假日或缺调休上班日），见 <see cref="StatutoryHolidayYear.HasCompleteArrangement"/>。</summary>
    Incomplete,
    /// <summary>租户的节假日法域与这份安排不同，不能拿别国的放假安排去填。</summary>
    OtherRegion,
    Disabled,
    Created,
    Filled,
    /// <summary>默认日历已有条目或排除记录：可能是 HR 按公司口径调过的，只提醒不写。</summary>
    SkippedNotEmpty,
    /// <summary>这一年没有启用中的默认日历，而 <c>DEFAULT</c> 编码的日历被 HR 停用了（不论停用前是不是默认）：
    /// HR 停用它就是不要系统自动管这一年，不另建一本。</summary>
    SkippedDefaultInactive,
    /// <summary>这一年没有默认日历，但 <c>DEFAULT</c> 编码已被一本非默认的启用日历占着：HR 动过这一年，不替他选默认。</summary>
    SkippedCodeTaken
}

/// <param name="Calendar">写入的日历；没写时为 null。</param>
/// <param name="ChangedDates">写入后类型变了的日期，用来算重算影响面。</param>
public sealed record AutoFillResult(AutoFillOutcome Outcome, HolidayCalendar? Calendar, IReadOnlyList<DateOnly> ChangedDates)
{
    public static AutoFillResult Skipped(AutoFillOutcome outcome) => new(outcome, null, []);
}

/// <param name="Calendar">结果为 <see cref="AutoFillOutcome.Filled"/> 时是要填的那本空默认日历，其余为 null。</param>
public sealed record AutoFillJudgment(AutoFillOutcome Outcome, HolidayCalendar? Calendar);

/// <summary>把已发布的国家放假安排填进当前租户那一年的默认日历，只填空的。
///
/// 只碰默认日历：别的编码（如夜班专用日历）是 HR 按特殊口径维护的。
/// 只填空日历：空日历里不存在「公司调过的口径」或「故意删掉的日子」，自动写不会盖掉 HR 的判断。
/// 重算影响面在应用层编排，这里只负责建、填、判空。</summary>
public class StatutoryCalendarAutoFillManager : DomainService
{
    /// <summary>与界面「新建年度」建出的日历同一编码，HR 在两条路径下看到的是同一本。</summary>
    public const string DefaultCalendarCode = "DEFAULT";

    private readonly IHolidayCalendarRepository _calendars;
    private readonly HolidayCalendarManager _calendarManager;
    private readonly ISettingProvider _settings;
    private readonly IStringLocalizer<AttendanceResource> _localizer;

    public StatutoryCalendarAutoFillManager(IHolidayCalendarRepository calendars, HolidayCalendarManager calendarManager,
        ISettingProvider settings, IStringLocalizer<AttendanceResource> localizer)
    {
        _calendars = calendars;
        _calendarManager = calendarManager;
        _settings = settings;
        _localizer = localizer;
    }

    public virtual async Task<AutoFillResult> FillAsync(StatutoryHolidayYear published, CancellationToken cancellationToken = default)
    {
        var judgment = await JudgeAsync(published, cancellationToken);
        if (judgment.Outcome is not (AutoFillOutcome.Filled or AutoFillOutcome.Created))
            return AutoFillResult.Skipped(judgment.Outcome);

        var entries = published.Entries.Select(e => (e.Date, e.Type, e.Description, HolidayEntrySource.Statutory)).ToList();

        if (judgment.Calendar is { } calendar)
        {
            var changed = calendar.ChangedDates(entries);
            calendar.ReplaceEntries(entries);
            // 排班失效事件随保存发出；后续重算要从库里读到新条目
            await _calendars.UpdateAsync(calendar, autoSave: true, cancellationToken);
            return new AutoFillResult(AutoFillOutcome.Filled, calendar, changed);
        }

        calendar = new HolidayCalendar(GuidGenerator.Create(), CurrentTenant.Id, DefaultCalendarCode, published.Year, await DefaultNameAsync(published.Year));
        await _calendarManager.EnsureUniqueAsync(calendar);
        // 默认按年各一本：设好下一年的默认不会动到当年的默认
        await _calendarManager.SetDefaultAsync(calendar);
        var created = calendar.ChangedDates(entries);
        calendar.ReplaceEntries(entries);
        await _calendars.InsertAsync(calendar, autoSave: true, cancellationToken);
        return new AutoFillResult(AutoFillOutcome.Created, calendar, created);
    }

    /// <summary>按当前租户的设置与日历判定 <see cref="FillAsync"/> 会怎么做，不写库。
    /// 结果为 <see cref="AutoFillOutcome.Filled"/> 时带上要填的那本空默认日历，为 <see cref="AutoFillOutcome.Created"/> 时表示要新建；
    /// 其余都是不写的原因。界面上「为什么没自动填入」也按这一套判，不另写一份。</summary>
    public virtual async Task<AutoFillJudgment> JudgeAsync(StatutoryHolidayYear published, CancellationToken cancellationToken = default)
    {
        if (!published.Published) return new(AutoFillOutcome.NotPublished, null);
        if (!published.HasCompleteArrangement()) return new(AutoFillOutcome.Incomplete, null);
        if (!await SameRegionAsync(published.Region)) return new(AutoFillOutcome.OtherRegion, null);
        if (!await _settings.IsTrueAsync(AttendanceSettings.HolidaysAutoFill)) return new(AutoFillOutcome.Disabled, null);

        var calendar = await _calendars.FindDefaultAsync(published.Year, includeDetails: true, cancellationToken);
        if (calendar != null)
        {
            return calendar.Entries.Count > 0 || calendar.Exclusions.Count > 0
                ? new(AutoFillOutcome.SkippedNotEmpty, null)
                : new(AutoFillOutcome.Filled, calendar);
        }

        // 停用的日历不再带默认标记，「HR 动过这一年」只能按编码认
        var sameCode = await _calendars.GetListByCodeAsync(DefaultCalendarCode, published.Year, cancellationToken);
        if (sameCode.Any(c => c.IsActive)) return new(AutoFillOutcome.SkippedCodeTaken, null);
        if (sameCode.Count > 0) return new(AutoFillOutcome.SkippedDefaultInactive, null);
        return new(AutoFillOutcome.Created, null);
    }

    /// <summary>法域设置留空时不拦：设置定义有默认法域，留空只会出现在手工清空之后，按未指定处理。</summary>
    private async Task<bool> SameRegionAsync(string publishedRegion)
    {
        var region = await _settings.GetOrNullAsync(AttendanceSettings.HolidayRegion);
        return string.IsNullOrWhiteSpace(region) || StatutoryRegion.Matches(region.Trim(), publishedRegion);
    }

    /// <summary>后台作业没有请求文化，不指定会落到资源的默认语言；按租户默认语言出名称。</summary>
    private async Task<string> DefaultNameAsync(int year)
    {
        var language = await _settings.GetOrNullAsync(LocalizationSettingNames.DefaultLanguage);
        if (string.IsNullOrWhiteSpace(language)) return _localizer["HolidayCalendar:DefaultName", year].Value;
        using (CultureHelper.Use(language))
            return _localizer["HolidayCalendar:DefaultName", year].Value;
    }
}
