using Microsoft.Extensions.Localization;
using JcStack.AttendanceHost.Localization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Ui.Branding;

namespace JcStack.AttendanceHost;

[Dependency(ReplaceServices = true)]
public class AttendanceHostBrandingProvider : DefaultBrandingProvider
{
    private IStringLocalizer<AttendanceHostResource> _localizer;

    public AttendanceHostBrandingProvider(IStringLocalizer<AttendanceHostResource> localizer)
    {
        _localizer = localizer;
    }

    public override string AppName => _localizer["AppName"];
}
