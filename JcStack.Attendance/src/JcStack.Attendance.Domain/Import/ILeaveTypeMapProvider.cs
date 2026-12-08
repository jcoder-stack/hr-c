using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Import;

public interface ILeaveTypeMapProvider
{
    Task<IReadOnlyDictionary<string, LeaveType>> GetAsync();
}

public class SettingLeaveTypeMapProvider : ILeaveTypeMapProvider, ITransientDependency
{
    private readonly ISettingProvider _settingProvider;
    public SettingLeaveTypeMapProvider(ISettingProvider settingProvider) => _settingProvider = settingProvider;

    public virtual async Task<IReadOnlyDictionary<string, LeaveType>> GetAsync()
        => LeaveTypeMap.Parse(await _settingProvider.GetOrNullAsync(AttendanceSettings.ImportLeaveTypeMap));
}
