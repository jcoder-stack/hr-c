import pytest

from hrc_mcp.links import workbench_path


@pytest.mark.parametrize("tool, arguments, structured, expected", [
    # 某人某月：直达这个人这个月
    ("hrc_get_employee_period", {"employee": "zhangsan", "period": "2026-09"}, {"period": "2026-09", "employee": {"employeeId": "e1"}}, "/periods/2026-09/employees/e1"),
    # 周期下有专页的清单
    ("hrc_list_period_issues", {"period": "2026-09"}, {"period": "2026-09"}, "/periods/2026-09/issues"),
    # 批量导入：任务页
    ("hrc_bulk_import", {}, {"taskId": "t1", "month": "2026-09"}, "/imports/bulk/t1"),
    # 只重算一个月：周期工作台；几个月一起或没有周期：首页
    ("hrc_recalculate", {"periods": ["2026-09"]}, {}, "/periods/2026-09"),
    ("hrc_recalculate", {"periods": ["2026-08", "2026-09"]}, {}, "/home"),
    ("hrc_find_employee", {"query": "zhangsan"}, {}, "/home"),
    # 认不出的周期写法不拼进地址
    ("hrc_get_period_status", {"period": "九月"}, {}, "/home"),
])
def test_link_goes_to_the_most_relevant_page(tool, arguments, structured, expected):
    assert workbench_path(tool, arguments, structured) == expected
