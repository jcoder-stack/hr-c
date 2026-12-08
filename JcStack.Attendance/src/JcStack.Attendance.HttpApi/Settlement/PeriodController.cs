using System;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class PeriodController : AttendanceController, IPeriodAppService
{
    private readonly IPeriodAppService _service;
    public PeriodController(IPeriodAppService service) => _service = service;

    [HttpGet] public Task<ListResultDto<PeriodDto>> GetListAsync([FromQuery] DateOnly? from, [FromQuery] DateOnly? to) => _service.GetListAsync(from, to);
    [HttpGet("{code}")] public Task<PeriodWorkbenchDto> GetAsync(string code) => _service.GetAsync(code);
    [HttpGet("{code}/close-readiness")] public Task<PeriodCloseReadinessDto> GetCloseReadinessAsync(string code) => _service.GetCloseReadinessAsync(code);
    [HttpPost("{code}/summarize")] public Task<SummarizeResultDto> SummarizeAsync(string code) => _service.SummarizeAsync(code);
    [HttpPost("{code}/close")] public Task<SummarizeResultDto> CloseAsync(string code) => _service.CloseAsync(code);
    [HttpPost("{code}/reopen")] public Task<PeriodDto> ReopenAsync(string code, ReopenPeriodInput input) => _service.ReopenAsync(code, input);
    [HttpPost("{code}/recalculate")] public Task<RecalculationRunDto> RecalculateAsync(string code, RecalculatePeriodInput input) => _service.RecalculateAsync(code, input);
    [HttpPost("{code}/inspect")] public Task InspectAsync(string code) => _service.InspectAsync(code);
    [HttpGet("{code}/setup-issues")] public Task<SetupIssueListDto> GetSetupIssuesAsync(string code, [FromQuery] GetSetupIssueListInput input) => _service.GetSetupIssuesAsync(code, input);
}
