using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.EntityFrameworkCore;

/// <summary>
/// 子集合完全由聚合自己维护的仓储。ABP 默认的 Attach + Update 处理在别的工作单元里读出、已脱离跟踪的聚合时，
/// 子集合的增删会静默丢失（UpdateAsync）或抛并发异常（UpdateManyAsync）；这里改为按库里的现状对账子集合。
/// 使用前提：子集合只经聚合写入，别处直接写库的行会被当成「已移走」删掉；
/// 集合未加载时必须为 null（受保护构造函数不初始化集合），否则无从区分「没加载」与「全移走了」；
/// 集合要么整体加载要么不加载，只查出部分子行时 EF 会把集合建出来，没查到的行会被当成已移走。
/// </summary>
public abstract class EfCoreAggregateRepository<TEntity> : EfCoreRepository<IAttendanceDbContext, TEntity, Guid>
    where TEntity : class, IAggregateRoot<Guid>
{
    private static IReadOnlyList<INavigation>? _childCollections;
    private static readonly MethodInfo LoadChildrenMethod = typeof(EfCoreAggregateRepository<TEntity>)
        .GetMethod(nameof(LoadChildrenAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    protected EfCoreAggregateRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public override async Task<TEntity> UpdateAsync(TEntity entity, bool autoSave = false, CancellationToken cancellationToken = default)
    {
        await TrackDetachedAsync(new[] { entity }, cancellationToken);
        return await base.UpdateAsync(entity, autoSave, cancellationToken);
    }

    public override async Task UpdateManyAsync(IEnumerable<TEntity> entities, bool autoSave = false, CancellationToken cancellationToken = default)
    {
        var list = entities.ToList();
        await TrackDetachedAsync(list, cancellationToken);
        await base.UpdateManyAsync(list, autoSave, cancellationToken);
    }

    /// <summary>
    /// 已加载的子集合按库里的行对账：库里有的整行更新，没有的插入，库里有而集合里没有的删除；未加载（null）的集合原样不动。
    /// 库里有、集合里却没有的行也可能是别人刚删的——并发由聚合根的 ConcurrencyStamp 把关：子集合变化也会刷新它，
    /// 前提是 ABP 的 AbpEntityChangeOptions.PublishEntityUpdatedEventWhenNavigationChanges 与 UpdateAggregateRootWhenNavigationChanges 保持默认开启。
    /// </summary>
    protected virtual async Task TrackDetachedAsync(IReadOnlyCollection<TEntity> entities, CancellationToken cancellationToken)
    {
        var dbContext = await GetDbContextAsync();
        var detached = entities.Distinct().Where(e => dbContext.Entry(e).State == EntityState.Detached).ToList();
        if (detached.Count == 0) return;

        var token = GetCancellationToken(cancellationToken);
        var persisted = new HashSet<Guid>();
        var stale = new List<(TEntity Root, INavigation Navigation, object Child)>();
        foreach (var navigation in _childCollections ??= AggregateChildCollections.Describe(dbContext.Entry(detached[0]).Metadata))
        {
            var loaded = detached.Where(r => navigation.GetGetter().GetClrValue(r) != null).ToDictionary(r => r.Id);
            if (loaded.Count == 0) continue;

            var foreignKey = navigation.ForeignKey.Properties.Single();
            var rows = await (Task<List<object>>)LoadChildrenMethod.MakeGenericMethod(navigation.TargetEntityType.ClrType)
                .Invoke(null, new object[] { dbContext, foreignKey.Name, loaded.Keys.ToList(), token })!;
            var current = loaded.Values.SelectMany(r => (IEnumerable<object>)navigation.GetGetter().GetClrValue(r)!).Select(IdOf).ToHashSet();
            foreach (var row in rows)
            {
                persisted.Add(IdOf(row));
                if (!current.Contains(IdOf(row))) stale.Add((loaded[(Guid)foreignKey.GetGetter().GetClrValue(row)!], navigation, row));
            }
        }

        foreach (var root in detached)
            dbContext.ChangeTracker.TrackGraph(root, node => node.Entry.State =
                ReferenceEquals(node.Entry.Entity, root) || persisted.Contains(IdOf(node.Entry.Entity)) ? EntityState.Modified : EntityState.Added);

        foreach (var (root, navigation, child) in stale)
        {
            dbContext.Remove(child);
            // 附加为 Deleted 时 EF 会把它挂回聚合的集合，保存前读聚合会看到已移走的行
            navigation.GetCollectionAccessor()!.Remove(root, child);
        }
    }

    private static Guid IdOf(object entity) => ((IEntity<Guid>)entity).Id;

    private static async Task<List<object>> LoadChildrenAsync<TChild>(IAttendanceDbContext dbContext, string foreignKey, List<Guid> rootIds, CancellationToken cancellationToken)
        where TChild : class
        // 按外键取行已经限定了范围；租户等全局过滤器只会在保存时的上下文与读取时不同时漏行
        => (await dbContext.Set<TChild>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => rootIds.Contains(EF.Property<Guid>(x, foreignKey)))
                .ToListAsync(cancellationToken))
            .Cast<object>().ToList();
}

/// <summary>判断聚合能否交给 <see cref="EfCoreAggregateRepository{TEntity}"/> 按集合对账；不满足的直接拒绝，按集合对账会插重、漏删或误删。</summary>
public static class AggregateChildCollections
{
    public static IReadOnlyList<INavigation> Describe(IEntityType root)
    {
        if (root.GetSkipNavigations().Any())
            throw Unsupported(root, "含多对多导航");
        var navigations = root.GetNavigations().ToList();
        // 受保护构造函数就是 EF 物化时用的那个：它若初始化了集合，没加载的集合也是空集合而非 null
        var materialized = Activator.CreateInstance(root.ClrType, nonPublic: true)!;
        foreach (var navigation in navigations)
        {
            var child = navigation.TargetEntityType;
            if (!navigation.IsCollection || child.IsOwned())
                throw Unsupported(root, $"{navigation.Name} 不是普通子集合");
            if (!typeof(IEntity<Guid>).IsAssignableFrom(child.ClrType)
                || navigation.ForeignKey.Properties.Count != 1 || navigation.ForeignKey.Properties[0].ClrType != typeof(Guid))
                throw Unsupported(root, $"{navigation.Name} 的子实体或外键不是单个 Guid");
            if (child.GetNavigations().Any() || child.GetSkipNavigations().Any())
                throw Unsupported(root, $"{navigation.Name} 的子实体还带导航");
            // 已软删的行不在（经过滤的）集合里，对账时会被当成已移走，每次更新都再软删一遍
            if (typeof(ISoftDelete).IsAssignableFrom(child.ClrType))
                throw Unsupported(root, $"{navigation.Name} 的子实体可软删除");
            if (navigation.GetGetter().GetClrValue(materialized) != null)
                throw Unsupported(root, $"{navigation.Name} 在受保护构造函数里被初始化，未加载时不是 null");
        }
        return navigations;
    }

    private static NotSupportedException Unsupported(IEntityType root, string reason)
        => new($"{root.ClrType.Name} 不能按集合对账：{reason}");
}
