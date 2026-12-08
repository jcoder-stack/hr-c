using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Users;

namespace JcStack.Attendance.Users;

public class UserDisplayNameResolver : IUserDisplayNameResolver, ITransientDependency
{
    private readonly IAbpLazyServiceProvider _lazyServiceProvider;

    public UserDisplayNameResolver(IAbpLazyServiceProvider lazyServiceProvider)
    {
        _lazyServiceProvider = lazyServiceProvider;
    }

    public virtual async Task<IReadOnlyDictionary<Guid, string>> ResolveAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default)
    {
        var names = new Dictionary<Guid, string>();

        // 本模块可插到没装 Identity 的宿主上（模块测试即如此），那时没有查找实现，只能让调用方退回显示 id
        var lookup = _lazyServiceProvider.LazyGetService<IExternalUserLookupServiceProvider>();
        if (lookup == null)
        {
            return names;
        }

        // 调用方一次最多取个位数的 id，逐个查即可，不值得为批量再引入 Identity 的仓储
        foreach (var userId in userIds.Distinct())
        {
            var user = await lookup.FindByIdAsync(userId, cancellationToken);
            if (user == null)
            {
                continue;
            }

            // 中文场景下 Name 才是姓名，没填时退到账号
            var name = user.Name.IsNullOrWhiteSpace() ? user.UserName : user.Name;
            if (!name.IsNullOrWhiteSpace())
            {
                names[userId] = name!;
            }
        }

        return names;
    }
}
