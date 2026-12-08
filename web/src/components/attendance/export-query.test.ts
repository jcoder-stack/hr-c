import { describe, expect, it } from "vitest";
import {
  attendanceStatisticsExportUrl,
  departmentSheetsExportUrl,
  exportUrl,
  frontlineWorkbenchExportUrl,
  issueExportUrl,
  overtimeMachineExportUrl,
  overtimeReviewExportUrl,
  scheduleAnomalyExportUrl,
} from "./download";
import { exportUpstreamPath, parseExportSearch } from "./export-query";

/** ABP 的顺序 GUID：第三段以 7 开头、第四段变体位是 6，都不合 RFC 4122。 */
const SEQUENTIAL_GUID = "3a2383b6-d0f0-757e-638b-a89c8ec07b20";
const OTHER_GUID = "3a2383b6-d0f0-757e-638b-a89c8ec07b21";

function search(query: string): URL {
  return new URL(`https://app.local/api/export?${query}`);
}

describe("parseExportSearch", () => {
  it("接受 ABP 顺序 GUID——按 RFC 变体位校验会让整个导出请求 400", () => {
    const parsed = parseExportSearch(
      search(`kind=period&code=2026-08&format=xlsx&attendanceGroupId=${SEQUENTIAL_GUID}`),
    );
    expect(parsed.success).toBe(true);
  });

  it("重复的 departmentIds 收成数组，而不是只留最后一个", () => {
    const parsed = parseExportSearch(
      search(
        `kind=period&code=2026-08&format=csv&departmentIds=${SEQUENTIAL_GUID}&departmentIds=${OTHER_GUID}`,
      ),
    );
    expect(parsed.success && parsed.data.departmentIds).toEqual([SEQUENTIAL_GUID, OTHER_GUID]);
  });

  it("挡住改指别的上游端点、缺段与夹带参数的请求", () => {
    const rejected = [
      // 路径段只认字母数字与连字符
      "/api/export?kind=period&code=../../users",
      `/api/export?kind=correction-attachment&code=${SEQUENTIAL_GUID}&sub=../secrets`,
      // 缺附件 id，拼出来的上游路径会少一段
      `/api/export?kind=correction-attachment&code=${SEQUENTIAL_GUID}`,
      // 类型与日期必须是值本身，不能夹带别的键
      "/api/export?kind=issues&code=2026-09&issueTypes=1%26Status%3D0",
    ];
    for (const href of rejected) {
      expect(parseExportSearch(new URL(href, "https://app.local")).success, href).toBe(false);
    }
  });
});

describe("exportUpstreamPath", () => {
  it("多部门拼成重复的 DepartmentIds 键，不带方括号", () => {
    const path = exportUpstreamPath({
      kind: "period",
      code: "2026-08",
      format: "csv",
      departmentIds: [SEQUENTIAL_GUID, OTHER_GUID],
      includeSubDepartments: "false",
      attendanceGroupId: OTHER_GUID,
    });
    expect(path).not.toContain("%5B");
    const params = new URLSearchParams(path.split("?")[1]);
    expect(params.getAll("DepartmentIds")).toEqual([SEQUENTIAL_GUID, OTHER_GUID]);
    expect(params.get("IncludeSubDepartments")).toBe("false");
    expect(params.get("AttendanceGroupId")).toBe(OTHER_GUID);
    expect(params.get("Format")).toBe("csv");
  });

  it("月报对话框选的多个考勤组一路带到后端：导出链接 → 解析 → 上游地址", () => {
    // 这一路上任何一环漏掉 attendanceGroupIds，后端收到的就是「不限考勤组」，导出全员
    const href = exportUrl("period", "2026-10", {
      format: "xlsx",
      attendanceGroupIds: [SEQUENTIAL_GUID, OTHER_GUID],
    });
    const parsed = parseExportSearch(new URL(href, "https://app.local"));
    expect(parsed.success).toBe(true);
    if (!parsed.success) return;
    const params = new URLSearchParams(exportUpstreamPath(parsed.data).split("?")[1]);
    expect(params.getAll("AttendanceGroupIds")).toEqual([SEQUENTIAL_GUID, OTHER_GUID]);
  });

  it("没给格式时落回 xlsx，异常类不带查询串，纠正附件的两个 id 各占一段", () => {
    const params = new URLSearchParams(
      exportUpstreamPath({ kind: "period", code: "2026-08" }).split("?")[1],
    );
    // 后端已去掉这个参数的默认值
    expect(params.get("Format")).toBe("xlsx");
    expect(exportUpstreamPath({ kind: "issues", code: "2026-08" })).toBe(
      "/api/attendance/periods/2026-08/issues/export",
    );
    expect(
      exportUpstreamPath({ kind: "correction-attachment", code: SEQUENTIAL_GUID, sub: OTHER_GUID }),
    ).toBe(`/api/attendance/corrections/${SEQUENTIAL_GUID}/attachments/${OTHER_GUID}`);
  });
});

describe("个人考勤页的单人导出", () => {
  it("员工 id 从页面链接经 BFF 一路带到上游，丢了就会导出全员", () => {
    const link = exportUrl("period", "2026-08", { format: "xlsx", employeeId: SEQUENTIAL_GUID });
    const parsed = parseExportSearch(new URL(`https://app.local${link}`));
    expect(parsed.success).toBe(true);
    const params = new URLSearchParams(exportUpstreamPath(parsed.data!).split("?")[1]);
    expect(params.get("EmployeeId")).toBe(SEQUENTIAL_GUID);
  });
});

const DEPT = "3a1b2c3d-638b-4e5f-9a0b-1c2d3e4f5a6b";
const GROUP = "3a1b2c3d-638b-4e5f-9a0b-1c2d3e4f5a6c";
const EMP = "3a1b2c3d-638b-4e5f-9a0b-1c2d3e4f5a6d";

/** 走一遍浏览器链接 → BFF 解析 → 上游路径，和真实下载同一条链。 */
function upstreamOf(href: string): string {
  const parsed = parseExportSearch(new URL(href, "https://web.test"));
  if (!parsed.success) throw new Error(parsed.error.message);
  return exportUpstreamPath(parsed.data);
}

describe("核算异常导出", () => {
  it("按日视图的全部筛选原样带到上游，类型是重复键", () => {
    const href = issueExportUrl("2026-09", {
      From: "2026-09-10",
      To: "2026-09-20",
      DepartmentIds: `${DEPT},${GROUP}`,
      IncludeSubDepartments: "0",
      AttendanceGroupIds: `${GROUP},${DEPT}`,
      EmployeeId: EMP,
      IssueTypes: "1,8",
      Reviewed: "0",
      Status: "1",
      SkipCount: 50,
      MaxResultCount: 50,
      Filter: "张",
    });
    const url = new URL(upstreamOf(href), "https://api.test");
    expect(url.pathname).toBe("/api/attendance/periods/2026-09/issues/export");
    expect(url.searchParams.get("From")).toBe("2026-09-10");
    expect(url.searchParams.get("To")).toBe("2026-09-20");
    expect(url.searchParams.getAll("DepartmentIds")).toEqual([DEPT, GROUP]);
    expect(url.searchParams.get("IncludeSubDepartments")).toBe("false");
    expect(url.searchParams.getAll("AttendanceGroupIds")).toEqual([GROUP, DEPT]);
    expect(url.searchParams.get("EmployeeId")).toBe(EMP);
    expect(url.searchParams.getAll("IssueTypes")).toEqual(["1", "8"]);
    expect(url.searchParams.get("Reviewed")).toBe("false");
    expect(url.searchParams.get("Status")).toBe("1");
    // 分页与关键字不是导出的筛选
    expect([...url.searchParams.keys()]).not.toContain("SkipCount");
    expect([...url.searchParams.keys()]).not.toContain("Filter");

    const reviewed = new URL(upstreamOf(issueExportUrl("2026-09", { Reviewed: "1" })), "https://api.test");
    expect(reviewed.searchParams.get("Reviewed")).toBe("true");
  });

  it("留空的三态不进链接：含下级与不筛复核都是后端默认", () => {
    const href = issueExportUrl("2026-09", {
      DepartmentIds: DEPT,
      IncludeSubDepartments: "",
      Reviewed: "",
      Status: "",
      IssueTypes: "",
    });
    expect(new URL(upstreamOf(href), "https://api.test").search).toBe(`?DepartmentIds=${DEPT}`);
  });
});

describe("排班异常导出", () => {
  it("加班明细导出带上列表的筛选与排序，留空的不传", () => {
    const url = new URL(
      upstreamOf(
        overtimeReviewExportUrl("2026-10", {
          confirmed: false,
          comparison: 1,
          payType: 3,
          departmentId: "3a243191-7652-0eb4-44f6-99c6c2597bf7",
          includeSubDepartments: true,
          date: "2026-10-06",
          keyword: "emp09",
          byEmployee: true,
        }),
      ),
      "https://api.test",
    );
    expect(url.pathname).toBe("/api/attendance/periods/2026-10/overtime-reviews/export");
    expect(Object.fromEntries(url.searchParams)).toEqual({
      Confirmed: "false",
      Comparison: "1",
      PayType: "3",
      DepartmentId: "3a243191-7652-0eb4-44f6-99c6c2597bf7",
      IncludeSubDepartments: "true",
      Date: "2026-10-06",
      Filter: "emp09",
      ByEmployee: "true",
    });
    expect(new URL(upstreamOf(overtimeReviewExportUrl("2026-10", {})), "https://api.test").search).toBe("");
  });

  it("加班标签的待核对、与文员表不符、一线三类筛选也带到上游（schema 外的键会被丢掉）", () => {
    const url = new URL(
      upstreamOf(overtimeReviewExportUrl("2026-10", { pending: true, clerkMismatch: true, frontline: true })),
      "https://api.test",
    );
    expect(Object.fromEntries(url.searchParams)).toEqual({ Pending: "true", ClerkMismatch: "true", Frontline: "true" });
  });

  it.each([
    ["summary", "/api/attendance/periods/2026-10/frontline-workbench/export"],
    ["leave-chase", "/api/attendance/periods/2026-10/frontline-workbench/leave-chase/export"],
  ] as const)("一线工作台 %s 导出指到对应端点并带上对比项", (which, path) => {
    const url = new URL(upstreamOf(frontlineWorkbenchExportUrl("2026-10", which, 7)), "https://api.test");
    expect(url.pathname).toBe(path);
    expect(url.searchParams.get("compareItems")).toBe("7");
  });

  it("部门考勤表导出带上选中的表名与对比项，不选即全部", () => {
    const some = new URL(upstreamOf(departmentSheetsExportUrl("2026-10", ["产品B生产", "仓库考勤"], 7)), "https://api.test");
    expect(some.pathname).toBe("/api/attendance/periods/2026-10/department-sheets/export");
    expect(some.searchParams.getAll("Names")).toEqual(["产品B生产", "仓库考勤"]);
    expect(some.searchParams.get("CompareItems")).toBe("7");
    const all = new URL(upstreamOf(departmentSheetsExportUrl("2026-10", [], 7)), "https://api.test");
    expect(all.searchParams.has("Names")).toBe(false);
  });

  it("考勤统计导出把月份数与部门带到上游（schema 外的键会被丢掉，导出的就成了全公司单月）", () => {
    const url = new URL(upstreamOf(attendanceStatisticsExportUrl("2026-10", 3, "装配车间")), "https://api.test");
    expect(url.pathname).toBe("/api/attendance/statistics/export");
    expect(Object.fromEntries(url.searchParams)).toEqual({ Code: "2026-10", Months: "3", Department: "装配车间" });
  });

  it("按周期号指到排班异常导出", () => {
    const url = new URL(upstreamOf(scheduleAnomalyExportUrl("2026-09")), "https://api.test");
    expect(url.pathname).toBe("/api/attendance/periods/2026-09/schedule-anomalies/export");
  });
});

describe("加班打卡导出", () => {
  it("日期、部门、考勤组、异常、有效时长、达标趋势、关键字与排序都带到上游，分页不带", () => {
    const url = new URL(
      upstreamOf(
        overtimeMachineExportUrl({
          From: "2026-11-01",
          To: "2026-11-14",
          DepartmentId: DEPT,
          AttendanceGroupId: GROUP,
          HasIssue: true,
          Valid1Reached: false,
          Valid2Reached: true,
          TrendReached: false,
          Valid1HoursBelow: 16,
          Valid2HoursBelow: 12.5,
          Filter: "acct",
          Sorting: "workdayMinutes desc",
          SkipCount: 50,
          MaxResultCount: 50,
        }),
      ),
      "https://api.test",
    );
    expect(url.pathname).toBe("/api/attendance/overtime-machine/export");
    expect(Object.fromEntries(url.searchParams)).toEqual({
      From: "2026-11-01",
      To: "2026-11-14",
      DepartmentId: DEPT,
      AttendanceGroupId: GROUP,
      HasIssue: "true",
      Valid1Reached: "false",
      Valid2Reached: "true",
      TrendReached: "false",
      Valid1HoursBelow: "16",
      Valid2HoursBelow: "12.5",
      Filter: "acct",
      Sorting: "workdayMinutes desc",
    });
  });

  it("没有起止日期不放行，不让后端拿到空区间", () => {
    expect(parseExportSearch(search("kind=overtime-machine&code=2026-11&from=2026-11-01")).success).toBe(false);
  });
});
