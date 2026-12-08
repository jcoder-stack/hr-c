using System;

namespace JcStack.Attendance;

/// <summary>考勤模块的技术参数。宿主可在 appsettings 的 <c>Attendance</c> 节覆盖，默认值的出处见 README「后台任务」。</summary>
public class AttendanceOptions
{
    /// <summary>规则生效 / 失效日对账的运行间隔。</summary>
    public TimeSpan AssignmentRuleDateWorkerPeriod { get; set; } = TimeSpan.FromHours(24);

    /// <summary>规则生效 / 失效日对账往回看几天：宿主停机漏跑的那几天到来的规则，下次运行时补上。</summary>
    public int AssignmentRuleDateLookBackDays { get; set; } = 7;
}
