using System.Collections.Generic;

namespace JcStack.Attendance.Settlement;

/// <summary>一次配置异常巡检的结果：巡检出的问题行，以及组内探针本身是否跑失败了。</summary>
public sealed record SetupIssueScan(List<SetupIssueDto> Items, bool ProbeFailed);
