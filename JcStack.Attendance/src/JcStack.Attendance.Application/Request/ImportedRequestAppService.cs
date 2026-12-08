using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Timing;
using JcStack.Attendance.Users;
using JcStack.Attendance.Permissions;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Request;

[Authorize(AttendancePermissions.Requests.Default)]
public abstract class ImportedRequestAppService<TRequest, TDto> : AttendanceAppService, IImportedRequestAppService<TDto>
    where TRequest : ImportedRequestBase where TDto : ImportedRequestDtoBase
{
    protected IImportedRequestRepository<TRequest> Repository { get; }
    protected ImportedRequestAppService(IImportedRequestRepository<TRequest> repository) => Repository = repository;

    public virtual async Task<TDto> GetAsync(Guid id)
        => (await MapWithEmployeesAsync(new List<TRequest> { await Repository.GetAsync(id) })).Single();

    public virtual async Task<PagedResultDto<TDto>> GetListAsync(GetRequestListInput input)
    {
        var keywordEmployeeIds = await ResolveKeywordEmployeeIdsAsync(input.Filter);
        var count = await Repository.GetCountAsync(input.EmployeeId, input.From, input.To, input.Status, keywordEmployeeIds);
        var items = await Repository.GetPagedListAsync(input.EmployeeId, input.From, input.To, input.Status, keywordEmployeeIds, input.SkipCount, input.MaxResultCount);
        return new PagedResultDto<TDto>(count, await MapWithEmployeesAsync(items));
    }

    /// <summary>姓名与企微账号只解析当前这一页的人：员工数会超过单次查询上限，调用方无法靠取全量员工来查表。</summary>
    private async Task<List<TDto>> MapWithEmployeesAsync(List<TRequest> requests)
    {
        var dtos = ObjectMapper.Map<List<TRequest>, List<TDto>>(requests);
        var employees = (await LazyServiceProvider.LazyGetRequiredService<IEmployeeRepository>()
            .GetListByIdsAsync(dtos.Select(x => x.EmployeeId).Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        foreach (var dto in dtos)
        {
            if (!employees.TryGetValue(dto.EmployeeId, out var employee)) continue;
            dto.EmployeeName = employee.Name;
            dto.WeComAccount = employee.FindExternalId(ExternalIdProvider.WeCom);
        }
        var manual = dtos.Where(x => x.CorrectionId.HasValue && x.CreatorId.HasValue).ToList();
        if (manual.Count > 0)
        {
            var names = await LazyServiceProvider.LazyGetRequiredService<IUserDisplayNameResolver>().ResolveAsync(manual.Select(x => x.CreatorId!.Value));
            foreach (var dto in manual) dto.CreatorName = names.GetValueOrDefault(dto.CreatorId!.Value);
        }
        await FillHalfDayTimesAsync(requests, dtos);
        return dtos;
    }

    /// <summary>按半天申请的单型覆写：把上午 / 下午换算成班次上的起止。</summary>
    protected virtual Task FillHalfDayTimesAsync(List<TRequest> requests, List<TDto> dtos) => Task.CompletedTask;

    protected async Task ApplyHalfDayTimesAsync(IReadOnlyCollection<HalfDaySpan> spans, List<TDto> dtos, Action<TDto, DateTime?, DateTime?> assign)
    {
        if (spans.Count == 0) return;
        var times = await LazyServiceProvider.LazyGetRequiredService<HalfDayTimeResolver>().ResolveAsync(spans);
        var tz = await LazyServiceProvider.LazyGetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        foreach (var dto in dtos)
        {
            if (!times.TryGetValue(dto.Id, out var t)) continue;
            assign(dto, t.StartUtc is { } start ? LocalTime.ToLocal(start, tz) : null, t.EndUtc is { } end ? LocalTime.ToLocal(end, tz) : null);
        }
    }
}

public class LeaveRequestAppService : ImportedRequestAppService<LeaveRequest, LeaveRequestDto>, ILeaveRequestAppService
{
    public LeaveRequestAppService(ILeaveRequestRepository repository) : base(repository) { }

    protected override Task FillHalfDayTimesAsync(List<LeaveRequest> requests, List<LeaveRequestDto> dtos)
        => ApplyHalfDayTimesAsync(
            requests.Where(r => r.Granularity == RequestGranularity.HalfDay && r.StartPart.HasValue && r.EndPart.HasValue)
                .Select(r => new HalfDaySpan(r.Id, r.EmployeeId, RequestKind.Leave, r.LeaveType, r.DateFrom, r.DateTo, r.StartPart!.Value, r.EndPart!.Value)).ToList(),
            dtos, (dto, start, end) => { dto.ResolvedStartLocal = start; dto.ResolvedEndLocal = end; });
}

public class OutingRequestAppService : ImportedRequestAppService<OutingRequest, OutingRequestDto>, IOutingRequestAppService
{ public OutingRequestAppService(IOutingRequestRepository repository) : base(repository) { } }

public class BusinessTripRequestAppService : ImportedRequestAppService<BusinessTripRequest, BusinessTripRequestDto>, IBusinessTripRequestAppService
{
    public BusinessTripRequestAppService(IBusinessTripRequestRepository repository) : base(repository) { }

    protected override Task FillHalfDayTimesAsync(List<BusinessTripRequest> requests, List<BusinessTripRequestDto> dtos)
        => ApplyHalfDayTimesAsync(
            requests.Select(r => new HalfDaySpan(r.Id, r.EmployeeId, RequestKind.BusinessTrip, null, r.DateFrom, r.DateTo, r.StartPart, r.EndPart)).ToList(),
            dtos, (dto, start, end) => { dto.ResolvedStartLocal = start; dto.ResolvedEndLocal = end; });
}

public class MakeupRequestAppService : ImportedRequestAppService<MakeupRequest, MakeupRequestDto>, IMakeupRequestAppService
{ public MakeupRequestAppService(IMakeupRequestRepository repository) : base(repository) { } }
