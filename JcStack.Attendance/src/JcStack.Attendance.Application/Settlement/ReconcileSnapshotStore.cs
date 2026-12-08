using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using System.Threading.Tasks;
using JcStack.Attendance.Users;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;

namespace JcStack.Attendance.Settlement;

/// <summary>对账上传内容的保存与读取：企微月报每周期只留最近一次，重新上传整体覆盖；一线文员表按文件取在用的那份。</summary>
public class ReconcileSnapshotStore : ITransientDependency
{
    private readonly IReconcileSnapshotRepository _snapshots;
    private readonly IUserDisplayNameResolver _userNames;
    private readonly IGuidGenerator _guids;
    private readonly ICurrentTenant _tenant;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;

    public ReconcileSnapshotStore(IReconcileSnapshotRepository snapshots, IUserDisplayNameResolver userNames, IGuidGenerator guids, ICurrentTenant tenant, ICurrentUser user, IClock clock)
    {
        _snapshots = snapshots; _userNames = userNames; _guids = guids; _tenant = tenant; _user = user; _clock = clock;
    }

    public virtual async Task<ReconcileSnapshot> SaveAsync(string periodCode, ReconcileSnapshotKind kind, IEnumerable<string> fileNames, string payload)
    {
        var snapshot = await _snapshots.FindAsync(periodCode, kind);
        var isNew = snapshot == null;
        snapshot ??= new ReconcileSnapshot(_guids.Create(), _tenant.Id, periodCode, kind);
        snapshot.Replace(string.Join("、", fileNames), payload, _clock.Now, _user.Id);
        if (isNew) await _snapshots.InsertAsync(snapshot, autoSave: true);
        else await _snapshots.UpdateAsync(snapshot, autoSave: true);
        return snapshot;
    }

    public virtual Task<ReconcileSnapshot?> FindAsync(string periodCode, ReconcileSnapshotKind kind) => _snapshots.FindAsync(periodCode, kind);

    /// <summary>这个周期对账在用的文员表：每个文件名最近一次、没回滚的那份。</summary>
    public virtual async Task<List<FrontlineSheetFile>> GetFrontlineFilesAsync(string periodCode)
        => FrontlineSheetFiles.Effective((await _snapshots.GetListAsync(periodCode, ReconcileSnapshotKind.FrontlineSheets)).SelectMany(FrontlineSheetFiles.Of));

    public virtual Task<IReadOnlyDictionary<Guid, string>> UserNamesAsync(IEnumerable<Guid?> ids)
        => _userNames.ResolveAsync(ids.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList());

    public virtual async Task<string?> SavedByNameAsync(ReconcileSnapshot snapshot)
        => snapshot.SavedBy is { } id ? (await _userNames.ResolveAsync(new[] { id })).GetValueOrDefault(id) : null;
}
