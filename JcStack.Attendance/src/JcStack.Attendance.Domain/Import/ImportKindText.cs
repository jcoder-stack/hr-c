namespace JcStack.Attendance.Import;

/// <summary>种类的中文名，只用于拼进给 HR 看的说明文本。</summary>
public static class ImportKindText
{
    public static string Of(ImportKind kind) => kind switch
    {
        ImportKind.HrRoster => "HR 花名册", ImportKind.Schedule => "排班表", ImportKind.Punch => "打卡",
        ImportKind.Leave => "请假", ImportKind.Outing => "外出", ImportKind.BusinessTrip => "出差", ImportKind.Makeup => "补卡",
        ImportKind.Roster => "在职花名册", ImportKind.Termination => "离职记录", ImportKind.Tag => "企微标签", ImportKind.Overtime => "加班申请", ImportKind.FrontlineSheet => "一线文员表", ImportKind.OvertimeMachine => "弹性时长打卡",
        _ => kind.ToString()
    };
}
