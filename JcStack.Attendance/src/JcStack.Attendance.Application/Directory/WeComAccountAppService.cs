using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Entities;

namespace JcStack.Attendance.Directory;

public class WeComAccountAppService : AttendanceAppService, IWeComAccountAppService
{
    private readonly IUnboundAccountRepository _unboundAccounts;
    private readonly IPendingAccountRowRepository _pendingRows;
    private readonly IEmployeeRepository _employees;
    private readonly EmployeeManager _employeeManager;
    private readonly PendingRowReplayer _replayer;
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly IImportBatchRepository _batches;
    private readonly IPunchRecordRepository _punches;
    private readonly ILeaveRequestRepository _leaveRequests;
    private readonly IOutingRequestRepository _outingRequests;
    private readonly IBusinessTripRequestRepository _tripRequests;
    private readonly IMakeupRequestRepository _makeupRequests;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public WeComAccountAppService(IUnboundAccountRepository unboundAccounts, IPendingAccountRowRepository pendingRows,
        IEmployeeRepository employees, EmployeeManager employeeManager, PendingRowReplayer replayer, IClosedPeriodGuard closedPeriods,
        IImportBatchRepository batches, IPunchRecordRepository punches,
        ILeaveRequestRepository leaveRequests, IOutingRequestRepository outingRequests, IBusinessTripRequestRepository tripRequests, IMakeupRequestRepository makeupRequests,
        ITenantTimeZoneProvider tenantTimeZone)
    {
        _unboundAccounts = unboundAccounts;
        _pendingRows = pendingRows;
        _employees = employees;
        _employeeManager = employeeManager;
        _replayer = replayer;
        _closedPeriods = closedPeriods;
        _batches = batches;
        _punches = punches;
        _leaveRequests = leaveRequests;
        _outingRequests = outingRequests;
        _tripRequests = tripRequests;
        _makeupRequests = makeupRequests;
        _tenantTimeZone = tenantTimeZone;
    }

    [Authorize(AttendancePermissions.Employees.Default)]
    public virtual async Task<PagedResultDto<UnboundAccountDto>> GetListAsync(GetUnboundAccountListInput input)
    {
        var count = await _unboundAccounts.GetCountAsync(input.Status, input.Filter);
        var items = await _unboundAccounts.GetPagedListAsync(input.Status, input.Filter, input.SkipCount, input.MaxResultCount);

        var accounts = items.Select(a => a.Account).ToList();
        var rowCounts = await _pendingRows.CountByAccountsAsync(accounts);
        var batchGroups = await _pendingRows.GetBatchGroupsByAccountsAsync(accounts);
        var batches = (await _batches.GetListByIdsAsync(batchGroups.Select(g => g.ImportBatchId).Distinct().ToList()))
            .ToDictionary(b => b.Id);
        var boundEmployeeIds = items.Where(a => a.BoundEmployeeId.HasValue).Select(a => a.BoundEmployeeId!.Value).Distinct().ToList();
        var boundEmployees = (await _employees.GetListByIdsAsync(boundEmployeeIds)).ToDictionary(e => e.Id, e => e.Name);

        var dtos = items.Select(a => new UnboundAccountDto
        {
            Account = a.Account,
            SeenNames = a.SeenNames.ToList(),
            FirstSeen = a.FirstSeen,
            LastSeen = a.LastSeen,
            Reason = a.Reason,
            Status = a.Status,
            PendingRowCount = rowCounts.GetValueOrDefault(a.Account),
            BoundEmployeeId = a.BoundEmployeeId,
            BoundEmployeeName = a.BoundEmployeeId.HasValue ? boundEmployees.GetValueOrDefault(a.BoundEmployeeId.Value) : null,
            Batches = batchGroups.Where(g => g.Account == a.Account)
                .OrderByDescending(g => batches.TryGetValue(g.ImportBatchId, out var batch) ? batch.CreationTime : DateTime.MinValue)
                .Select(g => new UnboundAccountBatchDto
                {
                    BatchId = g.ImportBatchId,
                    FileName = batches.TryGetValue(g.ImportBatchId, out var batch) ? batch.FileName : string.Empty,
                    Kind = g.Kind,
                    RowCount = g.RowCount
                }).ToList()
        }).ToList();

        return new PagedResultDto<UnboundAccountDto>(count, dtos);
    }

    [Authorize(AttendancePermissions.Employees.BindAccount)]
    public virtual async Task<BindAccountPreviewDto> PreviewBindAsync(string account, Guid employeeId)
    {
        await GetUnboundAccountAsync(account);
        var employee = await _employees.GetAsync(employeeId);
        var rows = await _pendingRows.GetListByAccountAsync(account);

        // 概况快照是规则观察，不是打卡：只计入日期范围，不计入行数，否则预览会比绑定后实际写入的打卡多
        var rosterStart = await _batches.FindEarliestHrRosterMonthAsync();
        var counted = rows.Where(r => PendingRowCodec.IsCountedRow(r.Kind, r.Payload, rosterStart)).ToList();
        var dated = rows.Where(r => r.DataDate.HasValue).Select(r => r.DataDate!.Value).ToList();
        DateOnly? from = dated.Count > 0 ? dated.Min() : null;
        DateOnly? to = dated.Count > 0 ? dated.Max() : null;

        var closedRows = 0;
        if (from.HasValue && to.HasValue)
        {
            var closedRanges = await _closedPeriods.GetClosedRangesAsync(from.Value, to.Value);
            closedRows = counted.Count(r => r.DataDate.HasValue && closedRanges.Covers(r.DataDate.Value));
        }

        return new BindAccountPreviewDto
        {
            EmployeeName = employee.Name,
            ArchiveNo = employee.ArchiveNo,
            EmployeeCurrentAccount = employee.FindExternalId(ExternalIdProvider.WeCom),
            RowsByKind = counted.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Count()),
            DataFrom = from,
            DataTo = to,
            ClosedRows = closedRows
        };
    }

    [Authorize(AttendancePermissions.Employees.BindAccount)]
    public virtual async Task<BindAccountResultDto> BindAsync(string account, BindAccountInput input)
    {
        var unbound = await GetUnboundAccountAsync(account);
        var employee = await _employees.GetAsync(input.EmployeeId);

        var currentAccount = employee.FindExternalId(ExternalIdProvider.WeCom);
        if (currentAccount != null && currentAccount != account)
            throw new BusinessException(AttendanceErrorCodes.EmployeeAlreadyBound).WithData("Account", currentAccount);

        await _employeeManager.SetExternalIdAsync(employee, ExternalIdProvider.WeCom, account, ExternalIdBindingSource.Manual, unbound.SeenNames.FirstOrDefault());
        await _employees.UpdateAsync(employee);

        unbound.MarkBoundManually(employee.Id);
        await _unboundAccounts.UpdateAsync(unbound);

        var result = await _replayer.ReplayAsync(account, employee.Id);
        return new BindAccountResultDto
        {
            Created = result.Created,
            Updated = result.Updated,
            SkippedClosed = result.SkippedClosed,
            SkippedOther = result.SkippedOther,
            BatchIds = result.BatchIds.ToList()
        };
    }

    [Authorize(AttendancePermissions.Employees.BindAccount)]
    public virtual async Task IgnoreAsync(string account)
    {
        var unbound = await GetUnboundAccountAsync(account);
        unbound.Ignore();
        await _unboundAccounts.UpdateAsync(unbound);
        await _pendingRows.DeleteByAccountAsync(account);
    }

    [Authorize(AttendancePermissions.Employees.BindAccount)]
    public virtual async Task<UnbindAccountResultDto> UnbindAsync(Guid employeeId)
    {
        var employee = await _employees.GetAsync(employeeId);
        var account = employee.RemoveExternalId(ExternalIdProvider.WeCom);
        if (account == null) throw new BusinessException(AttendanceErrorCodes.EmployeeHasNoWeComAccount);
        await _employees.UpdateAsync(employee);

        var unbound = await _unboundAccounts.FindByAccountAsync(account);
        if (unbound != null)
        {
            unbound.Unbind();
            await _unboundAccounts.UpdateAsync(unbound);
        }
        else
        {
            var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
            await _unboundAccounts.InsertAsync(new UnboundAccount(GuidGenerator.Create(), CurrentTenant.Id, account,
                new[] { employee.Name }, today, today, UnboundAccountReason.UnboundByHr).Unbind());
        }

        var batchIds = (await _punches.GetImportBatchIdsAsync(employeeId))
            .Concat(await _leaveRequests.GetImportBatchIdsAsync(employeeId))
            .Concat(await _outingRequests.GetImportBatchIdsAsync(employeeId))
            .Concat(await _tripRequests.GetImportBatchIdsAsync(employeeId))
            .Concat(await _makeupRequests.GetImportBatchIdsAsync(employeeId))
            .Distinct().ToList();
        var affected = await _batches.GetImportedRefsAsync(batchIds);

        return new UnbindAccountResultDto
        {
            Account = account,
            AffectedBatchIds = affected.Select(b => b.Id).ToList(),
            AffectedBatches = affected.Select(b => new ImportBatchRefDto { BatchId = b.Id, FileName = b.FileName, Kind = b.Kind }).ToList()
        };
    }

    private async Task<UnboundAccount> GetUnboundAccountAsync(string account)
        => await _unboundAccounts.FindByAccountAsync(account) ?? throw new EntityNotFoundException(typeof(UnboundAccount), account);
}
