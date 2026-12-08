# 权限拒绝提示要给 HR 看，不能直接甩后端权限 key；名字照抄宿主 zh-Hans 本地化文件，是 UI 文案不是业务参数。
_NAMES: dict[str, str] = {
    "Attendance.Employees": "员工",
    "Attendance.Employees.Update": "编辑员工",
    "Attendance.Employees.BindAccount": "绑定企微账号",
    "Attendance.Employees.Terminate": "登记离职与返聘",
    "Attendance.Shifts": "班次",
    "Attendance.Shifts.Create": "新建班次",
    "Attendance.Shifts.Update": "编辑班次",
    "Attendance.AttendanceGroups": "考勤组",
    "Attendance.AttendanceGroups.Create": "新建考勤组",
    "Attendance.AttendanceGroups.Update": "编辑考勤组",
    "Attendance.Assignments": "员工分配",
    "Attendance.Assignments.Create": "新建分配",
    "Attendance.Assignments.Update": "编辑分配",
    "Attendance.EmployeeTags": "员工标签",
    "Attendance.EmployeeTags.Create": "新建标签",
    "Attendance.EmployeeTags.Update": "编辑标签",
    "Attendance.Schedules": "排班表",
    "Attendance.HolidayCalendars": "节假日日历",
    "Attendance.HolidayCalendars.Create": "新建节假日日历",
    "Attendance.HolidayCalendars.Update": "编辑节假日日历",
    "Attendance.Calculation": "考勤核算",
    "Attendance.Calculation.Recalculate": "发起重算",
    "Attendance.Periods": "结算周期",
    "Attendance.Periods.Summarize": "汇总周期",
    "Attendance.Periods.Export": "导出月报",
    "Attendance.Corrections": "人工纠正",
    "Attendance.Punches": "打卡记录",
    "Attendance.Requests": "假勤申请记录",
    "Attendance.Imports": "数据导入",
    "Attendance.Imports.Create": "执行导入",
}


def display(key: str) -> str:
    return _NAMES.get(key, key)
