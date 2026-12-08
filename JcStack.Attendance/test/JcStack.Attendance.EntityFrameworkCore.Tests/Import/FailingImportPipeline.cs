using System;
using System.IO;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Import;

/// <summary>让指定种类的导入在流水线入口（或解析时）抛异常，用来验证批量导入对单项失败的处理；默认全部为空，原样放行。</summary>
public class ImportFailureInjection : ISingletonDependency
{
    public ImportKind? FailKind { get; set; }
    public bool FailDryRun { get; set; }
    public bool ThrowNonBusiness { get; set; }
    /// <summary>解析这一种类时抛出非业务异常。</summary>
    public ImportKind? ParseThrowKind { get; set; }

    public void Reset() { FailKind = null; FailDryRun = false; ThrowNonBusiness = false; ParseThrowKind = null; }
}

[Dependency(ReplaceServices = true)]
[ExposeServices(typeof(ImportFileParser))]
public class FailingImportFileParser : ImportFileParser
{
    private readonly ImportFailureInjection _injection;

    public FailingImportFileParser(ImportFailureInjection injection, IWeComFileReader reader, ImportFormatRegistry formats) : base(reader, formats)
    {
        _injection = injection;
    }

    public override ImportParseResultBase? TryParse(ImportKind kind, Stream stream, out string? failureReason)
    {
        if (_injection.ParseThrowKind == kind) throw new InvalidOperationException(FailingImportPipeline.NonBusinessMessage);
        return base.TryParse(kind, stream, out failureReason);
    }
}

[Dependency(ReplaceServices = true)]
[ExposeServices(typeof(AttendanceImportPipeline))]
public class FailingImportPipeline : AttendanceImportPipeline
{
    public const string NonBusinessMessage = "secret-internal-detail";
    public const string BusinessReason = "InjectedReason";

    private readonly ImportFailureInjection _injection;

    public FailingImportPipeline(ImportFailureInjection injection, IImportBatchRepository batches, ImportBatchManager manager, EmployeeDirectorySync directory,
        PunchImporter punchImporter, LeaveImporter leaveImporter, OutingImporter outingImporter, BusinessTripImporter tripImporter, MakeupImporter makeupImporter,
        RosterImporter rosterImporter, TerminationImporter terminationImporter, TagImporter tagImporter, ScheduleImporter scheduleImporter, EmploymentChangeRescheduler employmentRescheduler, ScheduleRegenerationRequester scheduleRegeneration,
        ITenantTimeZoneProvider tenantTimeZone, IEmployeeAssignmentRepository assignments, IAttendanceGroupRepository groups, ScheduleHorizonManager horizon,
        RuleNameMatcher ruleNameMatcher, EmployeeRuleSpanManager ruleSpans,
        IUnitOfWorkManager unitOfWorkManager, ICancellationTokenProvider cancellationTokenProvider, IClock clock,
        IBackgroundJobManager jobs, ICurrentTenant currentTenant, IEmployeeRepository employees,
        HrRosterImporter hrRosterImporter, RosterAssignmentWriter rosterAssignments, HrRosterImportedGate rosterGate,
        WeComAccountBinder binder, IPendingAccountRowRepository pendingRows, IGuidGenerator guidGenerator, PendingRowReplayer replayer, OvertimeRequestImporter overtimeImporter,
        OvertimeMachine.OvertimeMachinePersonManager overtimeMachinePeople)
        : base(batches, manager, directory, punchImporter, leaveImporter, outingImporter, tripImporter, makeupImporter,
            rosterImporter, terminationImporter, tagImporter, scheduleImporter, employmentRescheduler, scheduleRegeneration,
            tenantTimeZone, assignments, groups, horizon, ruleNameMatcher, ruleSpans,
            unitOfWorkManager, cancellationTokenProvider, clock, jobs, currentTenant, employees,
            hrRosterImporter, rosterAssignments, rosterGate, binder, pendingRows, guidGenerator, replayer, overtimeImporter, overtimeMachinePeople)
    {
        _injection = injection;
    }

    public override Task<ImportBatch> RunAsync(ImportPayload payload)
    {
        if (_injection.FailKind == payload.Kind && _injection.FailDryRun == payload.DryRun)
            throw _injection.ThrowNonBusiness
                ? new InvalidOperationException(NonBusinessMessage)
                : new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid).WithData("Reason", BusinessReason);
        return base.RunAsync(payload);
    }
}
