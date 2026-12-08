using Volo.Abp.Settings;

namespace JcStack.AttendanceHost.Settings;

public class AttendanceHostSettingDefinitionProvider : SettingDefinitionProvider
{
    public override void Define(ISettingDefinitionContext context)
    {
        //Define your own settings here. Example:
        //context.Add(new SettingDefinition(AttendanceHostSettings.MySetting1));
    }
}
