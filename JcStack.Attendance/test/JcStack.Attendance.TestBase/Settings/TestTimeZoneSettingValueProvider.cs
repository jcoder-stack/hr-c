using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Settings;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Settings;

public class TestTimeZoneSettingValueProvider : SettingValueProvider
{
    // "T" 与 ABP 内置 TenantSettingValueProvider 的 Name 冲突，改用不重名的标识
    public override string Name => "AttTestTz";

    public TestTimeZoneSettingValueProvider(ISettingStore settingStore) : base(settingStore) { }

    public override Task<string?> GetOrNullAsync(SettingDefinition setting)
        => Task.FromResult(setting.Name == TimingSettingNames.TimeZone ? "Asia/Shanghai" : null);

    public override Task<List<SettingValue>> GetAllAsync(SettingDefinition[] settings)
        => Task.FromResult(settings.Where(s => s.Name == TimingSettingNames.TimeZone)
            .Select(s => new SettingValue(s.Name, "Asia/Shanghai")).ToList());
}
