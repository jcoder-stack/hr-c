using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace JcStack.Attendance.Users;

/// <summary>按身份用户 id 取显示名，用于把审计字段里的 id 变成人看得懂的名字。</summary>
public interface IUserDisplayNameResolver
{
    /// <summary>返回能查到名字的 id；查不到的 id 不出现在结果里，由调用方决定如何回退。</summary>
    Task<IReadOnlyDictionary<Guid, string>> ResolveAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default);
}
