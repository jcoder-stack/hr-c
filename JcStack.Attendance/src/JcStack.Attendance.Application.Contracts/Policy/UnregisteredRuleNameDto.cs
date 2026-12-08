using System;

namespace JcStack.Attendance.Policy;

/// <summary>对应表里没有登记的企微规则名：涉及多少人、最早从哪天起，供待办与登记页使用。</summary>
[Serializable]
public class UnregisteredRuleNameDto
{
    public string RuleName { get; set; } = null!;
    /// <summary>去括号键；同键的几条规则名登记一次键即可全部对应。</summary>
    public string Key { get; set; } = null!;
    public int EmployeeCount { get; set; }
    public DateOnly FirstDate { get; set; }
}
