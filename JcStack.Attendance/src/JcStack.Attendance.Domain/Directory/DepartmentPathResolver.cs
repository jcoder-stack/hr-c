using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Services;
using Volo.Abp.Guids;

namespace JcStack.Attendance.Directory;

/// <summary>把企微的部门路径落到部门树上：公司是根节点，其下逐级 find-or-create。</summary>
public class DepartmentPathResolver : DomainService
{
    private readonly IDepartmentRepository _departments;

    public DepartmentPathResolver(IDepartmentRepository departments) => _departments = departments;

    /// <summary>一个人挂多个部门时企微用 `;` 连接多条完整路径；只取第一条时用这个。公司段保留。</summary>
    public static IReadOnlyList<string> Split(string? path) => SplitAll(path).FirstOrDefault() ?? Array.Empty<string>();

    /// <summary>企微 `;` 连接的全部部门路径，每条再按 `/` 切段；一个人可以同时挂多个部门，花名册导入要全部保留。公司段保留。</summary>
    public static IReadOnlyList<IReadOnlyList<string>> SplitAll(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Array.Empty<IReadOnlyList<string>>();
        return path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => (IReadOnlyList<string>)p.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(segments => segments.Count > 0)
            .ToList();
    }

    public virtual async Task<DepartmentPathSession> BeginAsync()
        => new(await _departments.GetListAsync(), _departments, GuidGenerator);
}

public class DepartmentPathSession
{
    private readonly List<Department> _all;
    private readonly IDepartmentRepository _repository;
    private readonly IGuidGenerator _guids;
    private readonly List<Department> _created = new();
    private readonly Dictionary<Guid, Guid> _pendingParent = new();
    private readonly HashSet<Guid> _touched = new();

    internal DepartmentPathSession(List<Department> all, IDepartmentRepository repository, IGuidGenerator guids)
    {
        _all = all; _repository = repository; _guids = guids;
    }

    public IReadOnlyList<Department> Created => _created;
    public IReadOnlyList<Department> Reparented => _all.Where(d => _pendingParent.ContainsKey(d.Id)).ToList();
    public IReadOnlySet<Guid> Touched => _touched;

    private Guid? ParentOf(Department d) => _pendingParent.TryGetValue(d.Id, out var p) ? p : d.ParentId;

    public Department? Resolve(IReadOnlyList<string> segments)
    {
        Department? current = null;
        for (var i = 0; i < segments.Count; i++)
        {
            var name = segments[i];
            var parentId = current?.Id;
            var next = _all.FirstOrDefault(d => ParentOf(d) == parentId && d.Name == name);
            // 部门树早先由打卡导入建出，那时丢掉了公司段，一级部门就是根；第一次按完整路径同步时把它挂到公司下，Id 不变，考勤组与规则绑定随之保留
            if (next == null && i == 1)
            {
                next = _all.FirstOrDefault(d => ParentOf(d) == null && d.Name == name && d.Id != current!.Id);
                if (next != null) _pendingParent[next.Id] = current!.Id;
            }
            if (next == null)
            {
                next = new Department(_guids.Create(), name, parentId);
                _all.Add(next); _created.Add(next);
            }
            _touched.Add(next.Id);
            current = next;
        }
        return current;
    }

    /// <summary>挂靠到这里才落到实体上：干跑不调用本方法，已跟踪的部门就不会被 UoW 顺带保存。</summary>
    public async Task SaveAsync()
    {
        if (_created.Count > 0) await _repository.InsertManyAsync(_created);
        var reparented = Reparented;
        foreach (var d in reparented) d.SetParent(_pendingParent[d.Id]);
        if (reparented.Count > 0) await _repository.UpdateManyAsync(reparented);
    }
}
