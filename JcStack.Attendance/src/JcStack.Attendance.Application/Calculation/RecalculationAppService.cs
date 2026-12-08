using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

[Authorize(AttendancePermissions.Calculation.Default)]
public class RecalculationAppService : AttendanceAppService, IRecalculationAppService
{
    private readonly RecalculationRunManager _manager;
    private readonly IRecalculationRunRepository _runs;
    private readonly IEmployeeRepository _employees;

    public RecalculationAppService(RecalculationRunManager manager, IRecalculationRunRepository runs, IEmployeeRepository employees) { _manager = manager; _runs = runs; _employees = employees; }

    [Authorize(AttendancePermissions.Calculation.Recalculate)]
    public virtual async Task<RecalculationRunDto> StartAsync(StartRecalculationInput input)
        => ObjectMapper.Map<RecalculationRun, RecalculationRunDto>(await _manager.StartAsync(input.From, input.To, input.EmployeeIds));

    public virtual async Task<RecalculationRunDto> GetAsync(Guid id) => await ToDtoAsync(await _runs.GetAsync(id));

    public virtual async Task<PagedResultDto<RecalculationRunDto>> GetListAsync(PagedResultRequestDto input)
        => new(await _runs.GetRunCountAsync(), ObjectMapper.Map<List<RecalculationRun>, List<RecalculationRunDto>>(await _runs.GetPagedListAsync(input.SkipCount, input.MaxResultCount)));

    [Authorize(AttendancePermissions.Calculation.Recalculate)]
    public virtual async Task<RecalculationRunDto> AbandonAsync(Guid id, AbandonRecalculationInput input)
    {
        var run = await _runs.GetAsync(id);
        // 作业可能正在并发更新计数，用条件更新放弃，避免乐观并发冲突
        if (!await _runs.TryAbandonAsync(id, input.Reason, Clock.Now))
            throw new BusinessException(AttendanceErrorCodes.RecalculationRunNotActive).WithData("RunId", id);
        return await ToDtoAsync(await _runs.GetAsync(id));
    }

    // 只有重算权限的账号也要看懂失败项是谁，姓名在这里补齐，前端不必再要员工权限
    private async Task<RecalculationRunDto> ToDtoAsync(RecalculationRun run)
    {
        var dto = ObjectMapper.Map<RecalculationRun, RecalculationRunDto>(run);
        if (dto.FailedItems.Count == 0) return dto;

        var names = (await _employees.GetListByIdsAsync(dto.FailedItems.Select(f => f.EmployeeId).Distinct().ToList())).ToDictionary(e => e.Id, e => e.Name);
        foreach (var item in dto.FailedItems)
            item.EmployeeName = names.GetValueOrDefault(item.EmployeeId, "");
        return dto;
    }
}
