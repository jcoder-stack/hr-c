using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/recalculation-runs")]
public class RecalculationController : AttendanceController, IRecalculationAppService
{
    private readonly IRecalculationAppService _service;
    public RecalculationController(IRecalculationAppService service) => _service = service;

    [HttpPost] public Task<RecalculationRunDto> StartAsync(StartRecalculationInput input) => _service.StartAsync(input);
    [HttpGet("{id}")] public Task<RecalculationRunDto> GetAsync(Guid id) => _service.GetAsync(id);
    [HttpGet] public Task<PagedResultDto<RecalculationRunDto>> GetListAsync([FromQuery] PagedResultRequestDto input) => _service.GetListAsync(input);
    [HttpPost("{id}/abandon")] public Task<RecalculationRunDto> AbandonAsync(Guid id, AbandonRecalculationInput input) => _service.AbandonAsync(id, input);
}
