using System;
using System.Collections.Generic;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Schedule;

/// <summary>预览用：把某个标签的成员换成待定的那一份，其余标签照常从库里解析。
/// 按标签而不是按规则生效——同一个标签可能被多条规则指向，只换一处会让它在一次规划里有两份成员。</summary>
public sealed record TagMembershipOverride(Guid TagId, IReadOnlyList<Employee> Members);
