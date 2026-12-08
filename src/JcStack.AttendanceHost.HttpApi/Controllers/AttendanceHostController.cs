using JcStack.AttendanceHost.Localization;
using Volo.Abp.AspNetCore.Mvc;

namespace JcStack.AttendanceHost.Controllers;

/* Inherit your controllers from this class.
 */
public abstract class AttendanceHostController : AbpControllerBase
{
    protected AttendanceHostController()
    {
        LocalizationResource = typeof(AttendanceHostResource);
    }
}
