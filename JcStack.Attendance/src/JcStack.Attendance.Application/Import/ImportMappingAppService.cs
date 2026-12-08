using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settings;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.SettingManagement;

namespace JcStack.Attendance.Import;

[Authorize(AttendancePermissions.Settings.Default)]
public class ImportMappingAppService : AttendanceAppService, IImportMappingAppService
{
    private readonly ILeaveTypeMapProvider _provider;
    private readonly ISettingManager _settingManager;

    public ImportMappingAppService(ILeaveTypeMapProvider provider, ISettingManager settingManager)
    {
        _provider = provider; _settingManager = settingManager;
    }

    public virtual async Task<LeaveTypeMapDto> GetLeaveTypesAsync()
        => new() { Map = (await _provider.GetAsync()).ToDictionary(kv => kv.Key, kv => kv.Value) };

    [Authorize(AttendancePermissions.Settings.Update)]
    public virtual async Task UpdateLeaveTypesAsync(LeaveTypeMapDto input)
    {
        if (input.Map.Keys.Any(string.IsNullOrWhiteSpace))
            throw new BusinessException(AttendanceErrorCodes.LeaveTypeMapInvalid).WithData("Value", "键不能为空");
        var normalized = input.Map.ToDictionary(kv => kv.Key.Trim(), kv => kv.Value);
        foreach (var kv in normalized)
        {
            if (!Enum.IsDefined(typeof(LeaveType), kv.Value))
                throw new BusinessException(AttendanceErrorCodes.LeaveTypeMapInvalid).WithData("Value", $"{kv.Key} → {(int)kv.Value}");
        }
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.ImportLeaveTypeMap, LeaveTypeMap.Serialize(normalized));
    }
}
