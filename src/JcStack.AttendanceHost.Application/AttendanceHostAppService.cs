using JcStack.AttendanceHost.Localization;
using Volo.Abp.Application.Services;

namespace JcStack.AttendanceHost;

/* Inherit your application services from this class.
 */
public abstract class AttendanceHostAppService : ApplicationService
{
    protected AttendanceHostAppService()
    {
        LocalizationResource = typeof(AttendanceHostResource);
    }
}
