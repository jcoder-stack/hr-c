using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Features;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Users;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Features;
using Volo.Abp.Users;

namespace JcStack.Attendance.McpKeys;

[Authorize(AttendancePermissions.McpKeys.Default)]
public class McpKeyAppService : AttendanceAppService, IMcpKeyAppService
{
    private readonly IMcpKeyRepository _repository;
    private readonly McpKeyManager _manager;
    private readonly IUserDisplayNameResolver _userNames;
    private readonly IFeatureChecker _features;
    private readonly IPermissionChecker _permissions;

    public McpKeyAppService(IMcpKeyRepository repository, McpKeyManager manager, IUserDisplayNameResolver userNames,
        IFeatureChecker features, IPermissionChecker permissions)
    {
        _repository = repository;
        _manager = manager;
        _userNames = userNames;
        _features = features;
        _permissions = permissions;
    }

    public virtual async Task<MyMcpKeyListDto> GetMyListAsync()
    {
        var keys = await _repository.GetListByUserAsync(CurrentUser.GetId());
        return new MyMcpKeyListDto
        {
            Items = keys.Select(k => ToDto(k, null)).ToList(),
            MaxPerUser = await _features.GetAsync<int>(AttendanceFeatures.McpKeys.MaxPerUser),
        };
    }

    public virtual async Task<CreatedMcpKeyDto> CreateAsync(CreateMcpKeyDto input)
    {
        var (key, plain) = await _manager.CreateAsync(CurrentUser.GetId(), input.Name, input.ExpiresAt);
        await _repository.InsertAsync(key, autoSave: true);
        return new CreatedMcpKeyDto { Key = ToDto(key, null), PlainKey = plain };
    }

    public virtual async Task RevokeAsync(Guid id)
    {
        var key = await GetManageableAsync(id);
        key.Revoke(CurrentUser.Id, Clock.Now);
        await _repository.UpdateAsync(key, autoSave: true);
    }

    public virtual async Task DeleteAsync(Guid id)
    {
        var key = await GetManageableAsync(id);
        key.EnsureDeletable(Clock.Now);
        await _repository.DeleteAsync(key, autoSave: true);
    }

    [Authorize(AttendancePermissions.McpKeys.ManageAll)]
    public virtual async Task<PagedResultDto<McpKeyDto>> GetListAsync(GetMcpKeyListInput input)
    {
        var count = await _repository.GetCountAsync(input.UserId);
        var keys = await _repository.GetPagedListAsync(input.UserId, input.SkipCount, input.MaxResultCount);
        var names = await _userNames.ResolveAsync(keys.Select(k => k.UserId));
        return new PagedResultDto<McpKeyDto>(count, keys.Select(k => ToDto(k, names.GetValueOrDefault(k.UserId))).ToList());
    }

    private async Task<McpKey> GetManageableAsync(Guid id)
    {
        var key = await _repository.GetAsync(id);
        // 类上的 [Authorize] 只保证能管自己的；动别人的另要 ManageAll
        if (key.UserId != CurrentUser.GetId() && !await _permissions.IsGrantedAsync(AttendancePermissions.McpKeys.ManageAll))
        {
            throw new AbpAuthorizationException(code: AbpAuthorizationErrorCodes.GivenPolicyHasNotGrantedWithPolicyName)
                .WithData("PolicyName", AttendancePermissions.McpKeys.ManageAll);
        }
        return key;
    }

    private McpKeyDto ToDto(McpKey key, string? ownerName) => new()
    {
        Id = key.Id,
        UserId = key.UserId,
        OwnerName = ownerName,
        Name = key.Name,
        Prefix = key.Prefix,
        CreationTime = key.CreationTime,
        ExpiresAt = key.ExpiresAt,
        LastUsedAt = key.LastUsedAt,
        RevokedAt = key.RevokedAt,
        Status = key.StatusAt(Clock.Now),
    };
}
