using JcStack.Attendance.Localization;
using Volo.Abp.Features;
using Volo.Abp.Localization;
using Volo.Abp.Validation.StringValues;

namespace JcStack.Attendance.Features;

public class AttendanceFeatureDefinitionProvider : FeatureDefinitionProvider
{
    public override void Define(IFeatureDefinitionContext context)
    {
        var group = context.AddGroup(AttendanceFeatures.GroupName, L("Feature:Attendance"));

        // 默认 5 把由业务方定，管理员在「MCP 密钥」页可改，出处写在 README；只数未撤销且未过期的
        group.AddFeature(
            AttendanceFeatures.McpKeys.MaxPerUser,
            defaultValue: "5",
            displayName: L("Feature:McpKeys.MaxPerUser"),
            valueType: new FreeTextStringValueType(new NumericValueValidator(0, 100)));
    }

    private static LocalizableString L(string name) => LocalizableString.Create<AttendanceResource>(name);
}
