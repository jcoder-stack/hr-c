using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Settings;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Settlement;

public class EfCoreConfigurationChangeTracker : IConfigurationChangeTracker, ITransientDependency
{
    private readonly IDbContextProvider<IAttendanceDbContext> _dbContextProvider;
    private readonly IDataFilter<ISoftDelete> _softDeleteFilter;
    private readonly ISettingProvider _settings;

    public EfCoreConfigurationChangeTracker(IDbContextProvider<IAttendanceDbContext> dbContextProvider, IDataFilter<ISoftDelete> softDeleteFilter, ISettingProvider settings)
    {
        _dbContextProvider = dbContextProvider; _softDeleteFilter = softDeleteFilter; _settings = settings;
    }

    public virtual async Task<DateTime?> GetLastChangedAtAsync(CancellationToken cancellationToken = default)
    {
        var db = await _dbContextProvider.GetDbContextAsync();
        var stamps = new List<DateTime?>();

        // 停用配置也会让已核算结果失效，软删行必须一起算；只放开软删过滤，租户过滤保持生效
        // 删除时间优先：删除是否顺带写 LastModificationTime 取决于 ABP 的审计实现，
        // 只认修改列的话，某个版本不写它就会让删掉旧配置这件事在时间戳上完全看不见
        using (_softDeleteFilter.Disable())
        {
            stamps.Add(await MaxAsync(db.Shifts.Select(x => (DateTime?)(x.DeletionTime ?? x.LastModificationTime ?? x.CreationTime)), cancellationToken));
            stamps.Add(await MaxAsync(db.AttendanceGroups.Select(x => (DateTime?)(x.DeletionTime ?? x.LastModificationTime ?? x.CreationTime)), cancellationToken));
            stamps.Add(await MaxAsync(db.HolidayCalendars.Select(x => (DateTime?)(x.DeletionTime ?? x.LastModificationTime ?? x.CreationTime)), cancellationToken));
            stamps.Add(await MaxAsync(db.RequestPolicies.Select(x => (DateTime?)(x.DeletionTime ?? x.LastModificationTime ?? x.CreationTime)), cancellationToken));
            stamps.Add(await MaxAsync(db.AssignmentRules.Select(x => (DateTime?)(x.DeletionTime ?? x.LastModificationTime ?? x.CreationTime)), cancellationToken));
            stamps.Add(await MaxAsync(db.EmployeeAssignments.Select(x => (DateTime?)(x.DeletionTime ?? x.LastModificationTime ?? x.CreationTime)), cancellationToken));
            stamps.Add(await MaxAsync(db.ScheduleOverrides.Select(x => (DateTime?)(x.DeletionTime ?? x.LastModificationTime ?? x.CreationTime)), cancellationToken));
        }

        stamps.Add(await GetSettingsChangedAtAsync());
        return stamps.Max();
    }

    private async Task<DateTime?> GetSettingsChangedAtAsync()
    {
        // 租户设置不是实体，没有审计列；由设置保存时自己盖时间戳
        var value = await _settings.GetOrNullAsync(AttendanceSettings.LastChangedAtUtc);
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var stamp) ? stamp : null;
    }

    private static Task<DateTime?> MaxAsync(IQueryable<DateTime?> query, CancellationToken cancellationToken)
        => query.MaxAsync(cancellationToken);
}
