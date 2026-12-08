using System;
using JcStack.Attendance.McpKeys;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Volo.Abp;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace JcStack.Attendance.EntityFrameworkCore;

public static class AttendanceDbContextModelCreatingExtensions
{
    private static readonly ValueConverter<IReadOnlyList<Guid?>, string> GuidListConverter = new(
        v => string.Join(',', v.Select(g => g.HasValue ? g.Value.ToString("N") : "")),
        s => string.IsNullOrEmpty(s) ? Array.Empty<Guid?>() : s.Split(',', StringSplitOptions.None).Select(x => x.Length == 0 ? (Guid?)null : Guid.ParseExact(x, "N")).ToArray());
    private static readonly ValueComparer<IReadOnlyList<Guid?>> GuidListComparer = new(
        (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, g) => HashCode.Combine(h, g)), v => v.ToArray());

    private static readonly ValueConverter<IReadOnlyList<DayOfWeek>, string> DayOfWeekListConverter = new(
        v => string.Join(',', v.Select(d => ((int)d).ToString())),
        s => string.IsNullOrEmpty(s) ? Array.Empty<DayOfWeek>() : s.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => (DayOfWeek)int.Parse(x)).ToArray());
    private static readonly ValueComparer<IReadOnlyList<DayOfWeek>> DayOfWeekListComparer = new(
        (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, d) => HashCode.Combine(h, d)), v => v.ToArray());

    private static readonly ValueConverter<List<Guid>, string> GuidListTextConverter = new(
        v => string.Join(',', v.Select(g => g.ToString("N"))),
        s => string.IsNullOrEmpty(s) ? new List<Guid>() : s.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Guid.ParseExact(x, "N")).ToList());
    private static readonly ValueComparer<List<Guid>> GuidListTextComparer = new(
        (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, g) => HashCode.Combine(h, g)), v => v.ToList());

    // 别名是整体读写的小集合，存 JSON 文本列即可，不值得为它单开一张表
    private static readonly ValueConverter<IReadOnlyList<string>, string> StringListJsonConverter = new(
        v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
        s => string.IsNullOrEmpty(s) ? new List<string>() : JsonSerializer.Deserialize<List<string>>(s, (JsonSerializerOptions?)null)!);
    private static readonly ValueComparer<IReadOnlyList<string>> StringListJsonComparer = new(
        (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, x) => HashCode.Combine(h, StringComparer.Ordinal.GetHashCode(x))), v => v.ToList());

    // 导出原文只写一次、不改，存 JSON 文本列
    private static readonly ValueConverter<IReadOnlyList<WeComRawCell>, string> RawCellsConverter = new(
        v => WeComRawCellsJson.Serialize(v),
        s => WeComRawCellsJson.Deserialize(s));
    private static readonly ValueComparer<IReadOnlyList<WeComRawCell>> RawCellsComparer = new(
        (a, b) => ReferenceEquals(a, b), v => v.Count, v => v);

    // 候选班次与时段整体读写，存 JSON 文本列；空即不匹配
    private static readonly ValueConverter<ShiftMatch?, string> ShiftMatchJsonConverter = new(
        v => JsonSerializer.Serialize(v!.Candidates, (JsonSerializerOptions?)null),
        s => ShiftMatch.Create(JsonSerializer.Deserialize<List<ShiftMatchCandidate>>(s, (JsonSerializerOptions?)null)!));
    private static readonly ValueComparer<ShiftMatch?> ShiftMatchComparer = new(
        (a, b) => Equals(a, b), v => v == null ? 0 : v.GetHashCode(), v => v);

    // 一版规则整体读写、写入后不再改，存 JSON 文本列
    private static readonly ValueConverter<AttendanceGroupRules, string> GroupRulesJsonConverter = new(
        v => AttendanceGroupRulesJson.Serialize(v),
        s => AttendanceGroupRulesJson.Deserialize(s));
    private static readonly ValueComparer<AttendanceGroupRules> GroupRulesComparer = new(
        (a, b) => Equals(a, b), v => v.GetHashCode(), v => v);

    // 班内休息段整体读写，存 JSON 文本列；空文本即没有
    private static readonly ValueConverter<IReadOnlyList<ShiftRestBreak>, string> RestBreaksJsonConverter = new(
        v => ShiftRulesJson.SerializeBreaks(v),
        s => ShiftRulesJson.DeserializeBreaks(s));
    private static readonly ValueComparer<IReadOnlyList<ShiftRestBreak>> RestBreaksComparer = new(
        (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, x) => HashCode.Combine(h, x)), v => v.ToList());

    private static readonly ValueConverter<ShiftRules, string> ShiftRulesJsonConverter = new(
        v => ShiftRulesJson.Serialize(v),
        s => ShiftRulesJson.Deserialize(s));
    private static readonly ValueComparer<ShiftRules> ShiftRulesComparer = new(
        (a, b) => Equals(a, b), v => v.GetHashCode(), v => v);

    // 加班来历整体读写，存 JSON 文本列；时段是 UTC，读回时把 Kind 标回 Utc
    private static readonly ValueConverter<OvertimeDetail?, string> OvertimeDetailJsonConverter = new(
        v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
        s => ReadOvertimeDetail(s));
    private static readonly ValueComparer<OvertimeDetail?> OvertimeDetailComparer = new(
        (a, b) => Equals(a, b), v => v == null ? 0 : v.GetHashCode(), v => v);

    private static OvertimeDetail ReadOvertimeDetail(string json)
    {
        var d = JsonSerializer.Deserialize<OvertimeDetail>(json, (JsonSerializerOptions?)null)!;
        return d with { Spans = d.Spans.Select(x => new UtcInterval(DateTime.SpecifyKind(x.Start, DateTimeKind.Utc), DateTime.SpecifyKind(x.End, DateTimeKind.Utc))).ToList() };
    }

    // 租户本地的墙上时刻，不带时区；用无偏移的格式存，读回的 Kind 为 Unspecified，
    // 比较（DateTime 相等忽略 Kind）与展示都不会被服务器时区挪动。
    // 保留亚秒（F 省略末尾的 0，整秒与原格式一致）：核对是否仍有效按 DateTime 精确相等判断，截断会让带毫秒的打卡一存就失效
    private const string LocalWallTimeFormat = "yyyy-MM-ddTHH:mm:ss.FFFFFFF";
    private static readonly ValueConverter<IReadOnlyList<DateTime>, string> LocalDateTimeListJsonConverter = new(
        v => JsonSerializer.Serialize(v.Select(d => d.ToString(LocalWallTimeFormat, CultureInfo.InvariantCulture)).ToList(), (JsonSerializerOptions?)null),
        s => string.IsNullOrEmpty(s)
            ? new List<DateTime>()
            : JsonSerializer.Deserialize<List<string>>(s, (JsonSerializerOptions?)null)!
                .Select(x => DateTime.ParseExact(x, LocalWallTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None)).ToList());
    private static readonly ValueComparer<IReadOnlyList<DateTime>> LocalDateTimeListJsonComparer = new(
        (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, x) => HashCode.Combine(h, x)), v => v.ToList());

    private static readonly ValueConverter<Dictionary<SetupIssueType, int>, string> SetupIssueCountsTextConverter = new(
        v => string.Join(',', v.Select(kv => kv.Key + "=" + kv.Value)),
        s => ParseSetupIssueCounts(s));

    // 枚举成员改名或删除后，旧行里会留下认不出的名字；跳过这几项而不是解析失败，
    // 否则整个周期的快照都读不出来，工作台连剩下的计数也看不到。
    // 新增类型之前写下的旧行没有这些键，补 0，与领域对象写入时的口径一致，读的人不必判断键在不在
    private static Dictionary<SetupIssueType, int> ParseSetupIssueCounts(string text)
    {
        var counts = Enum.GetValues<SetupIssueType>().ToDictionary(t => t, _ => 0);
        if (string.IsNullOrEmpty(text))
            return counts;
        foreach (var entry in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('=', 2);
            if (parts.Length == 2 && Enum.TryParse<SetupIssueType>(parts[0], out var type) && int.TryParse(parts[1], out var count))
                counts[type] = count;
        }
        return counts;
    }
    private static readonly ValueComparer<Dictionary<SetupIssueType, int>> SetupIssueCountsTextComparer = new(
        (a, b) => a!.Count == b!.Count && a.All(kv => b.ContainsKey(kv.Key) && b[kv.Key] == kv.Value),
        v => v.Aggregate(0, (h, kv) => HashCode.Combine(h, kv.Key, kv.Value)),
        v => new Dictionary<SetupIssueType, int>(v));

    private static readonly ValueConverter<Dictionary<AttendanceIssueFlags, int>, string> IssueTypeCountsTextConverter = new(
        v => string.Join(',', v.Select(kv => kv.Key + "=" + kv.Value)),
        s => ParseIssueTypeCounts(s));

    private static Dictionary<AttendanceIssueFlags, int> ParseIssueTypeCounts(string text)
    {
        var counts = new Dictionary<AttendanceIssueFlags, int>();
        if (string.IsNullOrEmpty(text))
            return counts;
        foreach (var entry in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('=', 2);
            if (parts.Length == 2 && Enum.TryParse<AttendanceIssueFlags>(parts[0], out var type) && int.TryParse(parts[1], out var count))
                counts[type] = count;
        }
        return counts;
    }

    private static readonly ValueComparer<Dictionary<AttendanceIssueFlags, int>> IssueTypeCountsTextComparer = new(
        (a, b) => a!.Count == b!.Count && a.All(kv => b.ContainsKey(kv.Key) && b[kv.Key] == kv.Value),
        v => v.Aggregate(0, (h, kv) => HashCode.Combine(h, kv.Key, kv.Value)),
        v => new Dictionary<AttendanceIssueFlags, int>(v));

    // SegmentResult 是 OwnsMany 的值对象，不走 AbpDbContext 对聚合根 DateTime 属性的 UTC 转换约定，
    // 需手动补上，否则重新加载后 Kind 变 Unspecified，与同一行的 CalculatedAtUtc（Utc）不一致
    private static readonly ValueConverter<DateTime, DateTime> UtcDateTimeConverter = new(
        v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
    private static readonly ValueConverter<DateTime?, DateTime?> UtcNullableDateTimeConverter = new(
        v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

    public static void ConfigureAttendance(
        this ModelBuilder builder)
    {
        Check.NotNull(builder, nameof(builder));

        builder.Entity<Department>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "Departments", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Code).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Name).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.HasIndex(x => new { x.TenantId, x.ParentId });
        });

        builder.Entity<EmployeeTag>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeeTags", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Name).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.Description).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => new { x.TenantId, x.ExternalTagId }).IsUnique().HasFilter("\"IsDeleted\" = false AND \"ExternalTagId\" IS NOT NULL").NullsNotDistinct();
        });

        builder.Entity<EmployeeTagMember>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeeTagMembers", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.TagId });
            b.HasIndex(x => new { x.TenantId, x.EmployeeId });
            b.HasIndex(x => new { x.TenantId, x.DepartmentId });
        });

        builder.Entity<Employee>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "Employees", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.EmployeeNo).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Name).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.ExternalGroupName).HasMaxLength(AttendanceConsts.MaxExternalGroupNameLength);
            b.Property(x => x.ExternalShiftText).HasMaxLength(AttendanceConsts.MaxExternalShiftTextLength);
            b.Property(x => x.Title).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.ArchiveNo).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Gender).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Grade).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.Factory).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.LaborEntity).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.RosterGroupName).HasMaxLength(AttendanceConsts.MaxExternalGroupNameLength);
            b.HasIndex(x => new { x.TenantId, x.ArchiveNo });
            b.HasMany(x => x.ExternalIds).WithOne().HasForeignKey(x => x.EmployeeId).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.EmployeeNo }).IsUnique().HasFilter("\"EmployeeNo\" IS NOT NULL AND \"IsDeleted\" = false").NullsNotDistinct();
            b.HasMany(x => x.Departments).WithOne().HasForeignKey(x => x.EmployeeId).IsRequired();
            // 部门归属几乎所有读点都要，逐处 includeDetails 容易漏，漏了就是静默的「没有部门」
            b.Navigation(x => x.Departments).AutoInclude();
            // 任职区间存成员工行上的一列 JSON：复杂类型不是导航，随行加载，脱离跟踪更新时整列重写，不走子集合对账
            b.Ignore(x => x.Employments);
            b.Ignore(x => x.ActiveSpans);
            b.ComplexCollection(typeof(List<EmploymentSpan>), "_employments", cb => cb.ToJson("Employments"));
            b.Ignore(x => x.FirstHireDate);
            b.Ignore(x => x.HireDates);
            b.Ignore(x => x.LeaveDates);
        });

        builder.Entity<EmployeeExternalId>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeeExternalIds", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Value).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.MatchedName).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.HasIndex(x => new { x.TenantId, x.Provider, x.Value }).IsUnique().NullsNotDistinct();
        });

        builder.Entity<EmployeeDepartment>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeeDepartments", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.DepartmentId });
            b.HasIndex(x => new { x.EmployeeId, x.DepartmentId }).IsUnique();
        });

        builder.Entity<EmployeeRuleSpan>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeeRuleSpans", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.RuleName).IsRequired().HasMaxLength(AttendanceConsts.MaxExternalGroupNameLength);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.DateFrom });
        });

        builder.Entity<EmployeeRuleObservation>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeeRuleObservations", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.RuleName).IsRequired().HasMaxLength(AttendanceConsts.MaxExternalGroupNameLength);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date });
            b.HasIndex(x => new { x.TenantId, x.ImportBatchId });
        });

        builder.Entity<WeComRawPunchRow>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "WeComRawPunchRows", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.WeComAccount).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Cells).IsRequired().HasConversion(RawCellsConverter, RawCellsComparer);
            b.HasIndex(x => new { x.TenantId, x.WeComAccount, x.Date });
            b.HasIndex(x => new { x.TenantId, x.ImportBatchId });
        });

        builder.Entity<UnboundAccount>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "UnboundAccounts", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Account).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.SeenNames).HasField("_seenNames").UsePropertyAccessMode(PropertyAccessMode.Field)
                .HasConversion(StringListJsonConverter, StringListJsonComparer);
            b.HasIndex(x => new { x.TenantId, x.Account }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<Shift>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "Shifts", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Code).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Name).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.RestBreaks).HasField("_restBreaks").UsePropertyAccessMode(PropertyAccessMode.Field)
                .HasConversion(RestBreaksJsonConverter, RestBreaksComparer);
            b.OwnsMany(x => x.Segments, sb =>
            {
                sb.ToTable(AttendanceDbProperties.DbTablePrefix + "ShiftSegments", AttendanceDbProperties.DbSchema);
                sb.WithOwner().HasForeignKey("ShiftId");
                sb.Property<int>("Id").ValueGeneratedOnAdd();
                sb.HasKey("Id");
                sb.HasIndex("ShiftId", nameof(CheckInSegment.Index)).IsUnique();
            });
            b.Navigation(x => x.Segments).HasField("_segments").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(x => x.Versions, vb =>
            {
                vb.ToTable(AttendanceDbProperties.DbTablePrefix + "ShiftVersions", AttendanceDbProperties.DbSchema);
                vb.WithOwner().HasForeignKey("ShiftId");
                vb.Property<int>("Id").ValueGeneratedOnAdd(); vb.HasKey("Id");
                // 同一天只能有一版；没有生效日的最早一版也只能有一条
                vb.HasIndex("ShiftId", nameof(ShiftVersion.EffectiveFrom)).IsUnique().NullsNotDistinct();
                vb.Property(v => v.Rules).HasColumnName("Rules").HasConversion(ShiftRulesJsonConverter, ShiftRulesComparer).IsRequired();
            });
            b.Navigation(x => x.Versions).HasField("_versions").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<HolidayCalendar>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "HolidayCalendars", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Code).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Name).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.OwnsMany(x => x.Entries, eb =>
            {
                eb.ToTable(AttendanceDbProperties.DbTablePrefix + "HolidayEntries", AttendanceDbProperties.DbSchema);
                eb.WithOwner().HasForeignKey("HolidayCalendarId");
                eb.Property<int>("Id").ValueGeneratedOnAdd();
                eb.HasKey("Id");
                eb.Property(e => e.Description).HasMaxLength(AttendanceConsts.MaxRemarkLength);
                eb.HasIndex("HolidayCalendarId", nameof(HolidayEntry.Date)).IsUnique();
            });
            b.OwnsMany(x => x.Exclusions, eb =>
            {
                eb.ToTable(AttendanceDbProperties.DbTablePrefix + "HolidayExclusions", AttendanceDbProperties.DbSchema);
                eb.WithOwner().HasForeignKey("HolidayCalendarId");
                eb.Property<int>("Id").ValueGeneratedOnAdd();
                eb.HasKey("Id");
                eb.HasIndex("HolidayCalendarId", nameof(HolidayExclusion.Date)).IsUnique();
            });
            b.Navigation(x => x.Entries).HasField("_entries").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Navigation(x => x.Exclusions).HasField("_exclusions").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.TenantId, x.Code, x.Year }).IsUnique().HasFilter("\"IsActive\" = true AND \"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => new { x.TenantId, x.Year }).IsUnique().HasFilter("\"IsDefault\" = true AND \"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<StatutoryHolidayYear>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "StatutoryHolidayYears", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Region).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.SourceName).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.LastError).HasMaxLength(AttendanceConsts.MaxFailureMessageLength);
            b.OwnsMany(x => x.Entries, eb =>
            {
                eb.ToTable(AttendanceDbProperties.DbTablePrefix + "StatutoryHolidayEntries", AttendanceDbProperties.DbSchema);
                eb.WithOwner().HasForeignKey("StatutoryHolidayYearId");
                eb.Property<int>("Id").ValueGeneratedOnAdd();
                eb.HasKey("Id");
                eb.Property(e => e.Description).HasMaxLength(AttendanceConsts.MaxRemarkLength);
                eb.HasIndex("StatutoryHolidayYearId", nameof(HolidayEntry.Date)).IsUnique();
            });
            b.Navigation(x => x.Entries).HasField("_entries").UsePropertyAccessMode(PropertyAccessMode.Field);
            // 不分租户，所以唯一索引上没有 TenantId；一年一地区一行
            b.HasIndex(x => new { x.Region, x.Year }).IsUnique().HasFilter("\"IsDeleted\" = false");
        });

        builder.Entity<AttendanceGroup>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "AttendanceGroups", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Code).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Name).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.HolidayCalendarCode).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.OwnsOne(x => x.WorkPattern, pb =>
            {
                pb.Property(p => p.Type).HasColumnName("PatternType");
                pb.Property(p => p.ShiftId).HasColumnName("PatternShiftId");
                pb.Property(p => p.AnchorDate).HasColumnName("PatternAnchorDate");
                pb.Property(p => p.RotationWeeks).HasColumnName("PatternRotationWeeks");
                pb.Property(p => p.RestDays).HasColumnName("PatternRestDays").HasConversion(DayOfWeekListConverter, DayOfWeekListComparer).HasMaxLength(32).IsRequired();
                pb.Property(p => p.AltRestDays).HasColumnName("PatternAltRestDays").HasConversion(DayOfWeekListConverter, DayOfWeekListComparer).HasMaxLength(32).IsRequired();
                pb.Property(p => p.Sequence).HasColumnName("PatternSequence").HasConversion(GuidListConverter, GuidListComparer).HasMaxLength(4000);
            });
            b.Navigation(x => x.WorkPattern).IsRequired();
            b.OwnsMany(x => x.OvertimeRules, rb =>
            {
                rb.ToTable(AttendanceDbProperties.DbTablePrefix + "AttendanceGroupOvertimeRules", AttendanceDbProperties.DbSchema);
                rb.WithOwner().HasForeignKey("AttendanceGroupId");
                rb.Property<int>("Id").ValueGeneratedOnAdd(); rb.HasKey("Id");
                rb.Property(r => r.Multiplier).HasPrecision(5, 2);
                rb.HasIndex("AttendanceGroupId", nameof(OvertimeRule.Category)).IsUnique();
            });
            b.Navigation(x => x.OvertimeRules).HasField("_overtimeRules").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Property(x => x.ShiftMatch).HasColumnName("ShiftMatch").HasConversion(ShiftMatchJsonConverter, ShiftMatchComparer);
            b.OwnsMany(x => x.Versions, vb =>
            {
                vb.ToTable(AttendanceDbProperties.DbTablePrefix + "AttendanceGroupVersions", AttendanceDbProperties.DbSchema);
                vb.WithOwner().HasForeignKey("AttendanceGroupId");
                vb.Property<int>("Id").ValueGeneratedOnAdd(); vb.HasKey("Id");
                // 同一天只能有一版；没有生效日的最早一版也只能有一条
                vb.HasIndex("AttendanceGroupId", nameof(AttendanceGroupVersion.EffectiveFrom)).IsUnique().NullsNotDistinct();
                vb.Property(v => v.Rules).HasColumnName("Rules").HasConversion(GroupRulesJsonConverter, GroupRulesComparer).IsRequired();
            });
            b.Navigation(x => x.Versions).HasField("_versions").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<RuleGroupMapping>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "RuleGroupMappings", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Name).IsRequired().HasMaxLength(AttendanceConsts.MaxExternalGroupNameLength);
            b.Ignore(x => x.IsExact);
            b.Ignore(x => x.NameKey);
            b.HasIndex(x => new { x.TenantId, x.Name });
        });

        builder.Entity<EmployeeAssignment>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeeAssignments", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Source, x.EffectiveDate }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => new { x.TenantId, x.AttendanceGroupId, x.EffectiveDate });
            b.HasIndex(x => x.RuleId);
            b.HasIndex(x => x.ImportBatchId);
        });

        builder.Entity<AssignmentRule>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "AssignmentRules", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.ExcludedEmployeeIds).HasConversion(GuidListTextConverter, GuidListTextComparer);
            b.HasIndex(x => new { x.TenantId, x.DepartmentId });
            b.HasIndex(x => new { x.TenantId, x.TagId });
        });

        builder.Entity<ScheduleOverride>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "ScheduleOverrides", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Reason).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasIndex(x => new { x.TenantId, x.Scope, x.TargetId, x.Date }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => x.ImportBatchId);
        });

        builder.Entity<OffScheduleReview>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "OffScheduleReviews", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Note).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.Property(x => x.Punches).IsRequired().HasConversion(LocalDateTimeListJsonConverter, LocalDateTimeListJsonComparer);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<EmployeeDaySchedule>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeeDaySchedules", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date }).IsUnique().NullsNotDistinct();
            b.HasIndex(x => new { x.TenantId, x.AttendanceGroupId, x.Date });
            b.HasIndex(x => new { x.TenantId, x.Date });
        });

        builder.Entity<PunchRecord>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "PunchRecords", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.ExternalRecordId).IsRequired().HasMaxLength(AttendanceConsts.MaxExternalRecordIdLength);
            b.Property(x => x.Remark).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasIndex(x => new { x.TenantId, x.Source, x.ExternalRecordId }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.PunchTimeUtc });
            b.HasIndex(x => new { x.TenantId, x.PunchTimeUtc });
            b.HasIndex(x => x.ImportBatchId);
        });

        builder.Entity<AttendanceCorrection>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "Corrections", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Payload).IsRequired();
            b.Property(x => x.Reason).IsRequired().HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.Property(x => x.RevokedReason).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.OwnsMany(x => x.Attachments, ab =>
            {
                ab.ToTable(AttendanceDbProperties.DbTablePrefix + "CorrectionAttachments", AttendanceDbProperties.DbSchema);
                ab.WithOwner().HasForeignKey(x => x.CorrectionId);
                ab.HasKey(x => x.Id);
                ab.Property(x => x.FileName).IsRequired().HasMaxLength(AttendanceConsts.MaxFileNameLength);
                ab.Property(x => x.ContentType).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
                ab.Property(x => x.Sha256).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
                ab.Property(x => x.BlobName).IsRequired().HasMaxLength(AttendanceConsts.MaxExternalRecordIdLength);
            });
            b.Navigation(x => x.Attachments).HasField("_attachments").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.DateFrom });
            b.HasIndex(x => new { x.TenantId, x.Status });
        });

        ConfigureImportedRequest<LeaveRequest>(builder, "LeaveRequests", b =>
        {
            b.Property(x => x.Category).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.StatedText).IsRequired().HasMaxLength(AttendanceConsts.MaxShortTextLength);
            b.Property(x => x.StatedDuration).HasPrecision(9, 2);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.DateFrom, x.DateTo });
        });
        ConfigureImportedRequest<OutingRequest>(builder, "OutingRequests", b =>
        {
            b.Property(x => x.Location).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.Property(x => x.StatedText).IsRequired().HasMaxLength(AttendanceConsts.MaxShortTextLength);
            b.Property(x => x.StatedDuration).HasPrecision(9, 2);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.DateFrom, x.DateTo });
        });
        ConfigureImportedRequest<BusinessTripRequest>(builder, "BusinessTripRequests", b =>
        {
            b.Property(x => x.Destination).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.Property(x => x.StatedText).IsRequired().HasMaxLength(AttendanceConsts.MaxShortTextLength);
            b.Property(x => x.StatedDuration).HasPrecision(9, 2);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.DateFrom, x.DateTo });
        });
        ConfigureImportedRequest<MakeupRequest>(builder, "MakeupRequests", b =>
        {
            b.Property(x => x.SlotText).HasMaxLength(AttendanceConsts.MaxShortTextLength);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date });
        });

        builder.Entity<ImportBatch>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "ImportBatches", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.FileName).IsRequired().HasMaxLength(AttendanceConsts.MaxFileNameLength);
            b.Property(x => x.FailureMessage).HasMaxLength(AttendanceConsts.MaxFailureMessageLength);
            b.HasMany(x => x.Rows).WithOne().HasForeignKey(x => x.ImportBatchId).IsRequired();
            b.HasMany(x => x.Skips).WithOne().HasForeignKey(x => x.ImportBatchId).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Kind, x.CreationTime });
        });

        builder.Entity<ImportBatchRow>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "ImportBatchRows", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.ExternalRecordId).HasMaxLength(AttendanceConsts.MaxExternalRecordIdLength);
            b.Property(x => x.EmployeeExternalId).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Message).IsRequired().HasMaxLength(AttendanceConsts.MaxImportMessageLength);
            b.HasIndex(x => new { x.ImportBatchId, x.RowNo });
        });

        builder.Entity<ImportBatchSkip>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "ImportBatchSkips", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.ImportBatchId, x.Reason }).IsUnique();
        });

        builder.Entity<BulkImportTask>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "BulkImportTasks", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.StopReason).HasMaxLength(AttendanceConsts.MaxFailureMessageLength);
            b.Property(x => x.RecalculatePeriods).HasConversion(StringListJsonConverter, StringListJsonComparer);
            b.HasMany(x => x.Files).WithOne().HasForeignKey(x => x.BulkImportTaskId).IsRequired();
            b.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.BulkImportTaskId).IsRequired();
            b.HasMany(x => x.Issues).WithOne().HasForeignKey(x => x.BulkImportTaskId).IsRequired();
            b.HasMany(x => x.Periods).WithOne().HasForeignKey(x => x.BulkImportTaskId).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Status });
            b.HasIndex(x => new { x.TenantId, x.CreationTime });
        });

        builder.Entity<BulkImportTaskFile>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "BulkImportTaskFiles", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.FileName).IsRequired().HasMaxLength(AttendanceConsts.MaxFileNameLength);
            b.Property(x => x.ContentHash).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.BlobName).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.SheetNames).HasMaxLength(AttendanceConsts.MaxImportMessageLength);
            b.Property(x => x.UnusedSheets).HasMaxLength(AttendanceConsts.MaxImportMessageLength);
            b.Property(x => x.Message).HasMaxLength(AttendanceConsts.MaxFailureMessageLength);
        });

        builder.Entity<BulkImportTaskItem>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "BulkImportTaskItems", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Sheet).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.AuxiliarySheets).HasMaxLength(AttendanceConsts.MaxImportMessageLength);
            b.Property(x => x.Warning).HasMaxLength(AttendanceConsts.MaxImportMessageLength);
            b.Property(x => x.PreviewFailure).HasMaxLength(AttendanceConsts.MaxFailureMessageLength);
            b.Property(x => x.RosterPreviewFailure).HasMaxLength(AttendanceConsts.MaxFailureMessageLength);
            b.Property(x => x.FailureMessage).HasMaxLength(AttendanceConsts.MaxFailureMessageLength);
        });

        builder.Entity<BulkImportTaskIssue>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "BulkImportTaskIssues", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.ExternalRecordId).HasMaxLength(AttendanceConsts.MaxExternalRecordIdLength);
            b.Property(x => x.Account).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Message).IsRequired().HasMaxLength(AttendanceConsts.MaxImportMessageLength);
        });

        builder.Entity<BulkImportTaskPeriod>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "BulkImportTaskPeriods", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.PeriodCode).IsRequired().HasMaxLength(AttendanceConsts.PeriodCodeLength);
            b.Property(x => x.ErrorCode).HasMaxLength(AttendanceConsts.MaxCodeLength);
        });

        builder.Entity<PendingAccountRow>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "PendingAccountRows", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Account).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.DedupeKey).IsRequired().HasMaxLength(AttendanceConsts.MaxDedupeKeyLength);
            b.Property(x => x.Payload).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Account });
            b.HasIndex(x => new { x.TenantId, x.ImportBatchId });
            b.HasIndex(x => new { x.TenantId, x.Kind, x.Account, x.DedupeKey }).IsUnique().NullsNotDistinct();
        });

        builder.Entity<RequestPolicy>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "RequestPolicies", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.Kind, x.LeaveType }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        // AbpDbContext.OnModelCreating 在 ConfigureAttendance 之前，会为约定发现的、含可写 DateTime 属性的非拥有类型
        // 显式调用 modelBuilder.Entity(...) 挂 DateTime 转换器；SegmentResult 有 DateTime 属性会被提前锁定为非拥有类型，
        // 需先 Ignore 才能被下面的 OwnsMany 声明为拥有类型。AppliedRequest/CalculationWarning 无 DateTime 属性，不受影响，无需 Ignore。
        builder.Ignore<SegmentResult>();
        builder.Entity<AttendanceDay>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "AttendanceDays", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.ComplexProperty(x => x.Figures);
            // EF Core 10 的复杂类型不能为空，原算值用 HasRawFigures 表达「这天没套用豁免」
            b.ComplexProperty(x => x.RawFigures);
            b.Property(x => x.OvertimeDetail).HasColumnName("OvertimeDetail").HasConversion(OvertimeDetailJsonConverter, OvertimeDetailComparer);
            b.OwnsMany(x => x.Segments, sb =>
            {
                sb.ToTable(AttendanceDbProperties.DbTablePrefix + "SegmentResults", AttendanceDbProperties.DbSchema);
                sb.WithOwner().HasForeignKey("AttendanceDayId");
                sb.Property<int>("Id").ValueGeneratedOnAdd(); sb.HasKey("Id");
                sb.HasIndex("AttendanceDayId", nameof(SegmentResult.Index)).IsUnique();
                sb.Property(s => s.PlannedStartUtc).HasConversion(UtcDateTimeConverter);
                sb.Property(s => s.PlannedEndUtc).HasConversion(UtcDateTimeConverter);
                sb.Property(s => s.ExpectedStartUtc).HasConversion(UtcDateTimeConverter);
                sb.Property(s => s.ExpectedEndUtc).HasConversion(UtcDateTimeConverter);
                sb.Property(s => s.CheckInUtc).HasConversion(UtcNullableDateTimeConverter);
                sb.Property(s => s.CheckOutUtc).HasConversion(UtcNullableDateTimeConverter);
            });
            b.Navigation(x => x.Segments).HasField("_segments").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(x => x.AppliedRequests, ab =>
            {
                ab.ToTable(AttendanceDbProperties.DbTablePrefix + "AppliedRequests", AttendanceDbProperties.DbSchema);
                ab.WithOwner().HasForeignKey("AttendanceDayId");
                ab.Property<int>("Id").ValueGeneratedOnAdd(); ab.HasKey("Id");
            });
            b.Navigation(x => x.AppliedRequests).HasField("_appliedRequests").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(x => x.Warnings, wb =>
            {
                wb.ToTable(AttendanceDbProperties.DbTablePrefix + "CalculationWarnings", AttendanceDbProperties.DbSchema);
                wb.WithOwner().HasForeignKey("AttendanceDayId");
                wb.Property<int>("Id").ValueGeneratedOnAdd(); wb.HasKey("Id");
                wb.Property(w => w.Code).IsRequired().HasMaxLength(AttendanceConsts.MaxWarningCodeLength);
                wb.Property(w => w.Message).IsRequired().HasMaxLength(AttendanceConsts.MaxRemarkLength);
            });
            b.Navigation(x => x.Warnings).HasField("_warnings").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            // (TenantId, Date, Figures_IssueFlags) 上的异常查询索引留在库里由迁移维护：
            // EF Core 10 的 HasIndex 只接受实体自身的属性，复杂类型成员无法参与索引声明。
            b.HasIndex(x => new { x.TenantId, x.AttendanceGroupId, x.Date });
            b.HasIndex(x => new { x.TenantId, x.ShiftId, x.Date });
        });

        builder.Entity<RecalculationRun>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "RecalculationRuns", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.EmployeeIds).HasConversion(GuidListTextConverter, GuidListTextComparer);
            b.Property(x => x.AbandonReason).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasMany(x => x.FailedItems).WithOne().HasForeignKey(x => x.RunId).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Status });
        });

        builder.Entity<RecalculationFailedItem>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "RecalculationFailedItems", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.ErrorCode).IsRequired().HasMaxLength(AttendanceConsts.MaxWarningCodeLength);
            b.Property(x => x.Message).IsRequired().HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasIndex(x => x.RunId);
        });

        builder.Entity<RecalculationRunEmployee>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "RecalculationRunEmployees", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            // 只存 RunId，不建导航属性/外键关系——跨聚合按约定只引用 Id
            b.HasIndex(x => new { x.RunId, x.EmployeeId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.RunId });
        });

        builder.Entity<SyncRun>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "SyncRuns", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.FailureReason).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.SyncRunId).IsRequired();
            b.Property(x => x.PeriodCode).HasMaxLength(AttendanceConsts.PeriodCodeLength);
            b.HasIndex(x => new { x.TenantId, x.Source, x.StartedAtUtc });
            b.HasIndex(x => new { x.Source, x.PeriodCode });
        });

        builder.Entity<WeComMemberPresence>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "WeComMemberPresences", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Account).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.HasIndex(x => new { x.TenantId, x.Account }).IsUnique().NullsNotDistinct();
        });

        builder.Entity<WeComUnwrittenPunch>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "WeComUnwrittenPunches", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date, x.PunchTimeUtc }).IsUnique().NullsNotDistinct();
        });

        builder.Entity<SyncRunItem>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "SyncRunItems", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.OaPersonId).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.JobNum).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.WeComAccount).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.ExternalKey).HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Message).IsRequired().HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasIndex(x => x.SyncRunId);
        });

        builder.Entity<AttendancePeriod>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "AttendancePeriods", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Code).IsRequired().HasMaxLength(AttendanceConsts.PeriodCodeLength);
            b.Property(x => x.ReopenReason).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => new { x.TenantId, x.DateFrom });
        });

        builder.Entity<EmployeePeriodSummary>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "EmployeePeriodSummaries", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.DepartmentName).HasMaxLength(AttendanceConsts.MaxDepartmentPathsLength);
            b.Property(x => x.AttendanceGroupName).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.LaborEntity).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.ComplexProperty(x => x.Figures, fb =>
            {
                fb.Property(x => x.AbsentDays).HasPrecision(6, 2);
                fb.Property(x => x.LeaveDays).HasPrecision(6, 2);
                fb.Property(x => x.OutingDays).HasPrecision(6, 2);
                fb.Property(x => x.BusinessTripDays).HasPrecision(6, 2);
                fb.Property(x => x.ActualWorkDays).HasPrecision(6, 2);
                fb.Property(x => x.CreditedLeaveDays).HasPrecision(6, 2);
                fb.Property(x => x.WeekdayActualWorkDays).HasPrecision(6, 2);
                fb.Property(x => x.WeekdayTotalAttendanceDays).HasPrecision(6, 2);
                fb.Ignore(x => x.TotalAttendanceDays);
                fb.Ignore(x => x.AbsenceDays);
            });
            b.OwnsMany(x => x.LeaveByType, lb =>
            {
                lb.ToTable(AttendanceDbProperties.DbTablePrefix + "SummaryLeaveByType", AttendanceDbProperties.DbSchema);
                lb.WithOwner().HasForeignKey("EmployeePeriodSummaryId");
                lb.Property<int>("Id").ValueGeneratedOnAdd(); lb.HasKey("Id");
                lb.Property(x => x.Days).HasPrecision(6, 2);
            });
            b.Navigation(x => x.LeaveByType).HasField("_leaveByType").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.TenantId, x.PeriodId, x.EmployeeId }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<PeriodInspection>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "PeriodInspections", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.PeriodCode).IsRequired().HasMaxLength(AttendanceConsts.PeriodCodeLength);
            b.Property(x => x.SetupIssueCounts).HasConversion(SetupIssueCountsTextConverter, SetupIssueCountsTextComparer);
            b.Property(x => x.IssueTypeCounts).HasConversion(IssueTypeCountsTextConverter, IssueTypeCountsTextComparer);
            b.HasIndex(x => new { x.TenantId, x.PeriodCode }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<ReconcileSnapshot>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "ReconcileSnapshots", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.PeriodCode).IsRequired().HasMaxLength(AttendanceConsts.PeriodCodeLength);
            b.Property(x => x.FileNames).IsRequired().HasMaxLength(AttendanceConsts.MaxReconcileFileNamesLength);
            b.Property(x => x.Payload).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.PeriodCode, x.Kind, x.ImportBatchId }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<DepartmentSheet>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "DepartmentSheets", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Name).IsRequired().HasMaxLength(DepartmentSheet.MaxNameLength);
            b.Property(x => x.Title).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<DepartmentSheetSource>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "DepartmentSheetSources", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.PeriodCode).IsRequired().HasMaxLength(AttendanceConsts.PeriodCodeLength);
            b.Property(x => x.FileKey).IsRequired().HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.Property(x => x.SheetName).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.BlockTitle).HasMaxLength(AttendanceConsts.MaxNameLength);
            b.HasIndex(x => new { x.TenantId, x.PeriodCode, x.FileKey, x.SheetName }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<OvertimeRequest>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "OvertimeRequests", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Position).HasMaxLength(AttendanceConsts.MaxShortTextLength);
            b.Property(x => x.Output).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.Property(x => x.Remark).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => new { x.TenantId, x.Date });
            b.HasIndex(x => x.ImportBatchId);
        });

        builder.Entity<OvertimeMachinePerson>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "OvertimeMachinePeople", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.MachineNo).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.MachineName).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.HasIndex(x => new { x.TenantId, x.MachineNo, x.MachineName }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => x.EmployeeId);
        });

        builder.Entity<OvertimeMachinePunch>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "OvertimeMachinePunches", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.PersonId, x.Date, x.MinuteOfDay }).IsUnique().NullsNotDistinct();
            b.HasIndex(x => x.ImportBatchId);
            b.HasIndex(x => new { x.PersonId, x.Date });
        });

        builder.Entity<OvertimeMachineRule>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "OvertimeMachineRules", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.AttendanceGroupId, x.EffectiveFrom }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
        });

        builder.Entity<OvertimeDecision>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "OvertimeDecisions", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => new { x.TenantId, x.Date });
        });

        builder.Entity<McpKey>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + "McpKeys", AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.Name).IsRequired().HasMaxLength(AttendanceConsts.MaxNameLength);
            b.Property(x => x.KeyHash).IsRequired().HasMaxLength(McpKeyConsts.HashLength);
            b.Property(x => x.Prefix).IsRequired().HasMaxLength(McpKeyConsts.PrefixLength);
            // 换令牌时跨租户按哈希查，这个索引不带 TenantId
            b.HasIndex(x => x.KeyHash).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.UserId });
        });
    }

    /// <summary>单租户部署 TenantId 全是 NULL，PostgreSQL 默认视 NULL 互不相等，含 TenantId 的唯一索引不加这个注解拦不住重复。
    /// 本模块不引用 Npgsql，用注解名而不是 AreNullsDistinct。</summary>
    private static IndexBuilder<T> NullsNotDistinct<T>(this IndexBuilder<T> index) => index.HasAnnotation("Npgsql:NullsDistinct", false);

    private static void ConfigureImportedRequest<TRequest>(ModelBuilder builder, string table, Action<EntityTypeBuilder<TRequest>> configure) where TRequest : ImportedRequestBase
    {
        builder.Entity<TRequest>(b =>
        {
            b.ToTable(AttendanceDbProperties.DbTablePrefix + table, AttendanceDbProperties.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.ExternalRecordId).IsRequired().HasMaxLength(AttendanceConsts.MaxCodeLength);
            b.Property(x => x.Reason).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.Property(x => x.Remark).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.Property(x => x.ApprovalComment).HasMaxLength(AttendanceConsts.MaxRemarkLength);
            b.HasIndex(x => new { x.TenantId, x.ExternalRecordId }).IsUnique().HasFilter("\"IsDeleted\" = false").NullsNotDistinct();
            b.HasIndex(x => x.ImportBatchId);
            configure(b);
        });
    }
}
