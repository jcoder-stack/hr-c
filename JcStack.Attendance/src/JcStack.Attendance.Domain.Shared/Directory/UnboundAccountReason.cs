namespace JcStack.Attendance.Directory;

/// <summary>账号进入待绑定清单的原因：决定 HR 在绑定界面看到的提示与可选动作。</summary>
public enum UnboundAccountReason
{
    /// <summary>账号不在在职花名册里。</summary>
    NotInRoster = 0,
    /// <summary>花名册里有重名，仅凭姓名分不清是哪个员工。</summary>
    DuplicateNameInRoster = 1,
    /// <summary>同一账号在不同批次里对应过多个姓名。</summary>
    MultipleNamesForAccount = 2,
    /// <summary>匹配到的员工已经绑定了另一个账号。</summary>
    EmployeeBoundToOtherAccount = 3,
    /// <summary>行里没有姓名可用于匹配。</summary>
    NoName = 4,
    /// <summary>HR 解绑过这个账号：同名员工虽在花名册上，也不再按姓名自动绑定，需 HR 手动绑定。</summary>
    UnboundByHr = 5
}
