using JcStack.Attendance.Localization;
using Volo.Abp.AspNetCore.Mvc;

namespace JcStack.Attendance;

public abstract class AttendanceController : AbpControllerBase
{
    protected AttendanceController()
    {
        LocalizationResource = typeof(AttendanceResource);
    }
}
