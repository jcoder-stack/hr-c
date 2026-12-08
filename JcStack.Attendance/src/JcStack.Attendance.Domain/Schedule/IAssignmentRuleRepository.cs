using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Schedule;

public interface IAssignmentRuleRepository : IBasicRepository<AssignmentRule, Guid>
{
    Task<List<AssignmentRule>> GetListByDepartmentIdsAsync(IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken = default);
    Task<List<AssignmentRule>> GetListByTagIdsAsync(IReadOnlyCollection<Guid> tagIds, CancellationToken cancellationToken = default);

    /// <summary>列表页取一页。两个 id 集合都为 null 表示不按关键字过滤；给了就取并集
    /// ——使用者只知道自己要找哪群人，不知道那条规则当初是按部门建的还是按标签建的。</summary>
    Task<List<AssignmentRule>> GetPagedListAsync(IReadOnlyCollection<Guid>? departmentIds, IReadOnlyCollection<Guid>? tagIds, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default);

    Task<long> GetCountAsync(IReadOnlyCollection<Guid>? departmentIds, IReadOnlyCollection<Guid>? tagIds, CancellationToken cancellationToken = default);

    /// <summary>全部标签规则。标签规则数量少（一个组织十几条），冲突检测一次取回比逐条查省往返。</summary>
    Task<List<AssignmentRule>> GetTagRulesAsync(CancellationToken cancellationToken = default);

    /// <summary>全部部门规则。一个员工可以同时在几个部门，裁决要看覆盖他的每一条，一次取回在内存里按部门树筛。</summary>
    Task<List<AssignmentRule>> GetDepartmentRulesAsync(CancellationToken cancellationToken = default);

    /// <summary>指向该标签的分配规则数，不分生效区间；删标签前据此拦下。</summary>
    Task<int> GetCountByTagAsync(Guid tagId, CancellationToken cancellationToken = default);

    Task<int> GetCountByGroupInRangeAsync(Guid groupId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>指向该组、生效区间没有整段落进 <paramref name="excluding"/> 的规则数；相邻区间先合并再比，横跨两个已封周期的也算整段落进。</summary>
    Task<int> CountByGroupAsync(Guid groupId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default);

    /// <summary>生效日落在 [<paramref name="from"/>, <paramref name="to"/>]，或失效日的次日落在这段里的规则——即这段日子里开始管人或刚停止管人的规则。</summary>
    Task<List<AssignmentRule>> GetListWithBoundaryInAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>指向该部门的分配规则数，不分生效区间——规则还在就说明这个部门仍是配置的一部分。</summary>
    Task<int> GetCountByDepartmentAsync(Guid departmentId, CancellationToken cancellationToken = default);
}
