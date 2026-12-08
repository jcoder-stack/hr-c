using System;

namespace JcStack.Attendance.Import;

public static class ImportKindExtensions
{
    /// <summary>在职花名册、离职记录、企微标签与 HR 花名册维护的是目录：就地更新、不可回滚。</summary>
    public static bool IsDirectorySource(this ImportKind kind) => kind is ImportKind.Roster or ImportKind.Termination or ImportKind.Tag or ImportKind.HrRoster;

    /// <summary>HR 花名册按月导入，批次的数据区间就是所属月份，覆盖查询要看得到它。</summary>
    public static bool HasDateCoverage(this ImportKind kind) => kind == ImportKind.HrRoster || !kind.IsDirectorySource();

    /// <summary>能按列版式认出并进批量导入的种类：员工改由 HR 花名册维护之后仍开放上传的七种，加上加班单。</summary>
    public static bool IsBulkImportable(this ImportKind kind) => kind is ImportKind.HrRoster or ImportKind.Schedule or ImportKind.Punch
        or ImportKind.Leave or ImportKind.Outing or ImportKind.BusinessTrip or ImportKind.Makeup or ImportKind.Overtime;

    /// <summary>上传入口已停用的种类：历史批次仍可查，新文件不再接收。</summary>
    public static bool IsRetiredUpload(this ImportKind kind) => kind is ImportKind.Roster or ImportKind.Termination or ImportKind.Tag;

    /// <summary>一线文员表只供一线人员对账比对，不进核算，也不算周期的数据齐备项。</summary>
    public static bool IsReconcileSource(this ImportKind kind) => kind == ImportKind.FrontlineSheet;

    /// <summary>一线文员表与加班机刷卡不进日核算：导入、撤回不需要重算，不受封账限制，也不算周期的数据齐备项。</summary>
    public static bool AffectsCalculation(this ImportKind kind) => kind is not (ImportKind.FrontlineSheet or ImportKind.OvertimeMachine);

    public static bool IsApproval(this ImportKind kind) => kind is ImportKind.Leave or ImportKind.Outing or ImportKind.BusinessTrip or ImportKind.Makeup;

    /// <summary>批量导入的种类间顺序：花名册先于一切（后面的文件按姓名绑定账号靠它），排班表先于打卡与审批。</summary>
    public static int BulkOrder(this ImportKind kind) => kind switch
    {
        ImportKind.HrRoster => 0, ImportKind.Schedule => 1, ImportKind.Punch => 2, ImportKind.Leave => 3,
        ImportKind.Outing => 4, ImportKind.BusinessTrip => 5, ImportKind.Makeup => 6,
        ImportKind.Overtime => 7, ImportKind.FrontlineSheet => 8, ImportKind.OvertimeMachine => 9,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}
