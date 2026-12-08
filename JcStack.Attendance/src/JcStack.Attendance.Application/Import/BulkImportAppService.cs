using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Users;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;

namespace JcStack.Attendance.Import;

[Authorize(AttendancePermissions.Imports.Default)]
public class BulkImportAppService : AttendanceAppService, IBulkImportAppService
{
    private readonly BulkImportManager _manager;
    private readonly IBulkImportTaskRepository _tasks;
    private readonly BulkImportPresenter _presenter;
    private readonly IUserDisplayNameResolver _names;
    private readonly IPermissionChecker _permissions;

    public BulkImportAppService(BulkImportManager manager, IBulkImportTaskRepository tasks, BulkImportPresenter presenter, IUserDisplayNameResolver names, IPermissionChecker permissions)
    {
        _manager = manager; _tasks = tasks; _presenter = presenter; _names = names; _permissions = permissions;
    }

    [Authorize(AttendancePermissions.Imports.Create)]
    public virtual async Task<BulkImportTaskDto> CreateAsync(CreateBulkImportInput input)
    {
        // 后台作业没有用户上下文，只认提交这一刻的授权；省略勾选又没有权限时只导入，不拒绝，读目录作业与 MCP 不一定带重算权限
        var periods = input.RecalculatePeriods
            ?? (await CanRecalculateAsync() ? BulkImportTask.DefaultRecalculatePeriods(input.Month).ToList() : new List<string>());
        if (periods.Count > 0) await EnsureCanRecalculateAsync();
        if (input.Files.Count(f => !BulkImportUpload.IsOfficeLockFile(f.FileName ?? string.Empty)) > AttendanceConsts.MaxBulkImportFiles) throw TooLarge();
        var uploads = new List<BulkImportUpload>();
        long total = 0;
        foreach (var file in input.Files)
        {
            var content = await ImportUploadReader.ReadAsync(file, AttendanceConsts.MaxImportFileBytes);
            total += content?.LongLength ?? file.ContentLength ?? 0;
            if (total > AttendanceConsts.MaxBulkImportBytes) throw TooLarge();
            uploads.Add(new BulkImportUpload(string.IsNullOrWhiteSpace(file.FileName) ? "未命名.xlsx" : file.FileName!, content));
        }
        return await _presenter.ToDtoAsync(await _manager.CreateAsync(input.Source, uploads, input.Month, periods, input.StartImmediately));
    }

    public virtual async Task<BulkImportTaskDto> GetAsync(Guid id) => await _presenter.ToDtoAsync(await _tasks.GetAsync(id));

    public virtual async Task<BulkImportTaskDto?> GetActiveAsync()
        => await _tasks.FindActiveAsync() is { } task ? await _presenter.ToDtoAsync(task) : null;

    public virtual async Task<PagedResultDto<BulkImportTaskSummaryDto>> GetListAsync(PagedResultRequestDto input)
    {
        var items = await _tasks.GetPagedListAsync(input.SkipCount, input.MaxResultCount);
        var names = await _names.ResolveAsync(items.Select(t => t.CreatorId).OfType<Guid>().Distinct().ToList());
        return new PagedResultDto<BulkImportTaskSummaryDto>(await _tasks.GetCountAsync(), items.Select(t => _presenter.ToSummary(t, names)).ToList());
    }

    [Authorize(AttendancePermissions.Imports.Create)]
    public virtual async Task<BulkImportTaskDto> UpdateOptionsAsync(Guid id, UpdateBulkImportOptionsInput input)
    {
        if (input.RecalculatePeriods.Count > 0) await EnsureCanRecalculateAsync();
        var task = await _tasks.GetAsync(id);
        await _manager.ChangeOptionsAsync(task, input.Month, input.RecalculatePeriods);
        await _tasks.UpdateAsync(task);
        return await _presenter.ToDtoAsync(task);
    }

    [Authorize(AttendancePermissions.Imports.Create)]
    public virtual async Task<BulkImportTaskDto> UpdateItemAsync(Guid id, Guid itemId, UpdateBulkImportItemInput input)
    {
        var task = await _tasks.GetAsync(id);
        await _manager.SetExcludedAsync(task, itemId, input.Excluded);
        await _tasks.UpdateAsync(task);
        return await _presenter.ToDtoAsync(task);
    }

    [Authorize(AttendancePermissions.Imports.Create)]
    public virtual async Task<BulkImportTaskDto> StartAsync(Guid id)
    {
        var task = await _tasks.GetAsync(id);
        await _manager.StartAsync(task);
        await _tasks.UpdateAsync(task);
        return await _presenter.ToDtoAsync(task);
    }

    [Authorize(AttendancePermissions.Imports.Create)]
    public virtual async Task<BulkImportTaskDto> DiscardAsync(Guid id)
    {
        var task = await _tasks.GetAsync(id);
        await _manager.DiscardAsync(task);
        await _tasks.UpdateAsync(task);
        return await _presenter.ToDtoAsync(task);
    }

    private Task<bool> CanRecalculateAsync() => _permissions.IsGrantedAsync(AttendancePermissions.Calculation.Recalculate);

    private async Task EnsureCanRecalculateAsync()
    {
        if (!await CanRecalculateAsync())
        {
            throw new AbpAuthorizationException(code: AbpAuthorizationErrorCodes.GivenPolicyHasNotGrantedWithPolicyName)
                .WithData("PolicyName", AttendancePermissions.Calculation.Recalculate);
        }
    }

    private static BusinessException TooLarge() => new BusinessException(AttendanceErrorCodes.BulkImportTooLarge)
        .WithData("MaxFiles", AttendanceConsts.MaxBulkImportFiles).WithData("MaxMb", AttendanceConsts.MaxBulkImportBytes / 1024 / 1024);
}
