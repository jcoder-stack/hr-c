using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Directory;

/// <summary>导入文件里出现的一个企微账号：该账号在文件里用过的原始姓名，以及它出现的日期范围。</summary>
public sealed record SeenAccount(string Account, IReadOnlyList<string> RawNames, DateOnly From, DateOnly To);

/// <summary>绑定结果：本次新绑上的账号、进入待绑定列表的账号、HR 已标记忽略的账号。</summary>
public sealed record BindingOutcome(IReadOnlyList<string> Bound, IReadOnlyList<string> Unbound, IReadOnlySet<string> Ignored);

/// <summary>把导入中出现的新企微账号按姓名自动绑定到花名册员工；姓名只要有一点歧义就不绑，交给 HR 在待绑定列表里处理——
/// 绑错人会把别人的打卡算到这名员工头上，比晚一步绑定代价大得多。</summary>
public class WeComAccountBinder : DomainService
{
    private readonly IEmployeeRepository _employees;
    private readonly IUnboundAccountRepository _unboundAccounts;
    private readonly EmployeeManager _employeeManager;

    public WeComAccountBinder(IEmployeeRepository employees, IUnboundAccountRepository unboundAccounts, EmployeeManager employeeManager)
    {
        _employees = employees;
        _unboundAccounts = unboundAccounts;
        _employeeManager = employeeManager;
    }

    /// <summary>只处理库里还没绑到任何员工的账号。非 dryRun 时绑定与待绑定记录都立即落库，调用方随后按账号查员工能查到。</summary>
    public virtual async Task<BindingOutcome> BindAsync(IReadOnlyCollection<SeenAccount> seen, bool dryRun, CancellationToken cancellationToken = default)
    {
        var employees = await _employees.GetListAsync(includeDetails: true, cancellationToken);
        // 主档姓名本身也可能带括号注记，两边按同一规则规整后再比
        var employeesByName = employees
            .Select(e => (Name: PersonName.Normalize(e.Name, ""), Employee: e))
            .Where(x => x.Name != null)
            .ToLookup(x => x.Name!, x => x.Employee, StringComparer.Ordinal);
        var boundAccounts = employees
            .Select(e => e.FindExternalId(ExternalIdProvider.WeCom))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        var accounts = seen
            .Where(s => !boundAccounts.Contains(s.Account))
            .GroupBy(s => s.Account, StringComparer.Ordinal)
            .Select(g => new SeenAccount(g.Key, g.SelectMany(s => s.RawNames).ToList(), g.Min(s => s.From), g.Max(s => s.To)))
            .ToList();
        if (accounts.Count == 0) return new BindingOutcome([], [], new HashSet<string>());

        var existing = (await _unboundAccounts.GetListByAccountsAsync(accounts.Select(a => a.Account).ToList(), cancellationToken))
            .ToDictionary(u => u.Account, StringComparer.Ordinal);
        var ignored = accounts
            .Where(a => existing.TryGetValue(a.Account, out var u) && u.Status == UnboundAccountStatus.Ignored)
            .Select(a => a.Account)
            .ToHashSet(StringComparer.Ordinal);

        var matches = accounts
            .Where(a => !ignored.Contains(a.Account))
            .Select(a => (Seen: a, Match: Match(a, employeesByName)))
            .ToList();

        // 同一批里两个账号落到同一名员工：谁先出现就归谁没有依据，两个都留给 HR
        var contested = matches
            .Where(m => m.Match.Employee != null)
            .GroupBy(m => m.Match.Employee!.Id)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();

        var bound = new List<string>();
        var unbound = new List<string>();
        var changedEmployees = new List<Employee>();
        var newUnbound = new List<UnboundAccount>();
        var changedUnbound = new List<UnboundAccount>();

        foreach (var (account, (employee, reason, matchedRaw)) in matches)
        {
            existing.TryGetValue(account.Account, out var row);
            var blocked = row is { AutoBindBlocked: true };
            if (employee != null && !contested.Contains(employee.Id) && !blocked)
            {
                bound.Add(account.Account);
                if (dryRun) continue;
                // 记下实际对上花名册的原始姓名（保留括号注记），供 HR 核对当时凭什么绑上
                var matchedName = TextClip.Clip(matchedRaw?.Trim(), AttendanceConsts.MaxNameLength);
                await _employeeManager.SetExternalIdAsync(employee, ExternalIdProvider.WeCom, account.Account,
                    ExternalIdBindingSource.AutoByName, matchedName);
                changedEmployees.Add(employee);
                if (row != null) changedUnbound.Add(row.MarkBound(employee.Id));
                continue;
            }

            unbound.Add(account.Account);
            if (dryRun) continue;
            // 解绑挡住的账号即使姓名唯一匹配也不绑：HR 已经认定那名同名员工不是它的主人，按「HR 解绑过」报
            var finalReason = employee == null ? reason
                : blocked && !contested.Contains(employee.Id) ? UnboundAccountReason.UnboundByHr
                : UnboundAccountReason.DuplicateNameInRoster;
            if (row == null)
                newUnbound.Add(new UnboundAccount(GuidGenerator.Create(), CurrentTenant.Id, account.Account, account.RawNames, account.From, account.To, finalReason));
            else
            {
                // 绑过的账号又成了无主账号（员工改绑了别的账号）：退回待处理，否则它永远不会再出现在待绑定列表里
                if (row.Status == UnboundAccountStatus.Bound) row.Reopen();
                changedUnbound.Add(row.Observe(account.RawNames, account.From, account.To, finalReason));
            }
        }

        if (!dryRun)
        {
            if (changedEmployees.Count > 0) await _employees.UpdateManyAsync(changedEmployees, autoSave: true, cancellationToken);
            if (newUnbound.Count > 0) await _unboundAccounts.InsertManyAsync(newUnbound, autoSave: true, cancellationToken);
            if (changedUnbound.Count > 0) await _unboundAccounts.UpdateManyAsync(changedUnbound, autoSave: true, cancellationToken);
        }

        return new BindingOutcome(bound, unbound, ignored);
    }

    /// <summary>返回唯一可绑定的员工；绑不了时员工为 null 并给出原因。
    /// 企微账号唯一且属于一个人：同一账号出现多个姓名时，没对上花名册的姓名忽略，对上的姓名合起来只指向一人才绑定。</summary>
    private static (Employee? Employee, UnboundAccountReason Reason, string? MatchedRawName) Match(SeenAccount account, ILookup<string, Employee> employeesByName)
    {
        var names = account.RawNames
            .Select(n => (Raw: n, Normalized: PersonName.Normalize(n, account.Account)))
            .Where(x => x.Normalized != null)
            .GroupBy(x => x.Normalized!, StringComparer.Ordinal)
            .Select(g => (Name: g.Key, Raw: g.First().Raw))
            .ToList();
        if (names.Count == 0) return (null, UnboundAccountReason.NoName, null);

        var hits = names
            .Select(n => (n.Raw, Candidates: employeesByName[n.Name]
                .Where(e => e.IsEmployedDuring(account.From, account.To))
                .ToList()))
            .Where(x => x.Candidates.Count > 0)
            .ToList();
        if (hits.Count == 0) return (null, UnboundAccountReason.NotInRoster, null);
        if (hits.Any(x => x.Candidates.Count > 1)) return (null, UnboundAccountReason.DuplicateNameInRoster, null);
        if (hits.Select(x => x.Candidates[0].Id).Distinct().Count() > 1) return (null, UnboundAccountReason.MultipleNamesForAccount, null);

        var candidate = hits[0].Candidates[0];
        return candidate.FindExternalId(ExternalIdProvider.WeCom) != null
            ? (null, UnboundAccountReason.EmployeeBoundToOtherAccount, null)
            : (candidate, default, hits[0].Raw);
    }
}
