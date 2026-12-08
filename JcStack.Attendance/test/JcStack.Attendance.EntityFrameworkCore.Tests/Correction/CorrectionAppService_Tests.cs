using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Shouldly;
using Volo.Abp.Security.Claims;
using Xunit;

namespace JcStack.Attendance.Correction;

public class CorrectionAppService_Tests : CorrectionTestBase
{
    private static readonly Guid Employee = AttendanceTestData.EmployeeAId;
    private static readonly DateOnly Workday = new(2025, 12, 3);

    private readonly ICorrectionAppService _corrections;
    private readonly IPeriodAppService _periods;
    private readonly IPeriodSummaryAppService _summaries;

    public CorrectionAppService_Tests()
    {
        _corrections = GetRequiredService<ICorrectionAppService>();
        _periods = GetRequiredService<IPeriodAppService>();
        _summaries = GetRequiredService<IPeriodSummaryAppService>();
    }

    private static CreateCorrectionInput Excuse(AttendanceIssueFlags flags, DateOnly? date = null) => new()
    {
        EmployeeId = Employee, Kind = CorrectionKind.ExcuseDay, DateFrom = date ?? Workday, DateTo = date ?? Workday,
        ExcusedFlags = flags, Reason = "设备整体故障，当天不追究"
    };

    [Fact]
    public async Task Preview_Shows_The_Effect_Without_Writing_Anything()
    {
        await SeedGroupAsync(Employee);
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var preview = await _corrections.PreviewAsync(Excuse(AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut | AttendanceIssueFlags.Absent));

        var day = preview.Days.Single(d => d.Date == Workday);
        day.Before.IssueFlags.ShouldNotBe(AttendanceIssueFlags.None);
        day.After.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        day.After.AbsentMinutes.ShouldBe(0);
        day.Changed.ShouldBeTrue();
        preview.Days.Count(d => d.Changed).ShouldBe(1);

        (await _corrections.GetListAsync(new GetCorrectionListInput { From = PeriodFrom, To = PeriodTo })).TotalCount.ShouldBe(0);
        (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == Workday).IssueFlags.ShouldNotBe(AttendanceIssueFlags.None);
    }

    /// <summary>作废预览的 after 就是这条纠正建之前的样子：先用新建预览的 before 记下原状，建好后再预览作废。</summary>
    private async Task<CorrectionPreviewDayDto> PreviewRevokeAfterCreatingAsync(CreateCorrectionInput input, DateOnly date)
    {
        var original = (await _corrections.PreviewAsync(input)).Days.Single(d => d.Date == date).Before;
        var created = await _corrections.CreateAsync(input);

        var day = (await _corrections.PreviewRevokeAsync(created.Id)).Days.Single(d => d.Date == date);

        day.After.ShouldBeEquivalentTo(original);
        day.Changed.ShouldBeTrue();
        return day;
    }

    [Fact]
    public async Task Revoke_Preview_Restores_The_Day_As_It_Was_Before_Each_Kind_Of_Correction()
    {
        await SeedGroupAsync(Employee);
        DateOnly excused = new(2025, 12, 1), added = Workday, voided = new(2025, 12, 4);
        await PunchAsync(Employee, added, "17:30");
        var punch = await PunchAsync(Employee, voided, "08:00");
        await PunchAsync(Employee, voided, "17:30");
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var excusal = await PreviewRevokeAfterCreatingAsync(Excuse(AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut | AttendanceIssueFlags.Absent, excused), excused);
        excusal.Before.AbsentMinutes.ShouldBe(0);
        excusal.After.AbsentMinutes.ShouldBeGreaterThan(0);

        var addedPunch = await PreviewRevokeAfterCreatingAsync(new CreateCorrectionInput
        {
            EmployeeId = Employee, Kind = CorrectionKind.AddPunch, PunchAtLocal = added.ToDateTime(new TimeOnly(8, 0)), Reason = "设备故障漏打卡"
        }, added);
        addedPunch.After.PunchCount.ShouldBe(addedPunch.Before.PunchCount - 1);

        var voidedPunch = await PreviewRevokeAfterCreatingAsync(new CreateCorrectionInput
        {
            EmployeeId = Employee, Kind = CorrectionKind.VoidPunch, PunchId = punch.Id, Reason = "代打卡，作废这张"
        }, voided);
        voidedPunch.Before.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeTrue();
        voidedPunch.After.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeFalse();
    }

    [Fact]
    public async Task AddPunch_Keeps_The_Makeup_Count_Choice_And_Defaults_To_Counting()
    {
        await SeedGroupAsync(Employee);
        var unchecked_ = await CreateAddPunchAsync(countAsMakeup: false);
        var omitted = await CreateAddPunchAsync(countAsMakeup: null);

        unchecked_.CountAsMakeup.ShouldBe(false);
        unchecked_.Detail.ShouldContain("不计补卡次数");
        omitted.CountAsMakeup.ShouldBe(true);
        omitted.Detail.ShouldNotContain("不计补卡次数");
    }

    private Task<CorrectionDto> CreateAddPunchAsync(bool? countAsMakeup) => _corrections.CreateAsync(new CreateCorrectionInput
    {
        EmployeeId = Employee, Kind = CorrectionKind.AddPunch, PunchAtLocal = Workday.ToDateTime(new TimeOnly(8, 0)),
        CountAsMakeup = countAsMakeup, Reason = "设备故障漏打卡"
    });

    [Fact]
    public async Task Revoke_Preview_Rejects_A_Correction_That_Is_Already_Revoked()
    {
        await SeedGroupAsync(Employee);
        var created = await _corrections.CreateAsync(Excuse(AttendanceIssueFlags.Absent));
        await _corrections.RevokeAsync(created.Id, new RevokeCorrectionInput { Reason = "判定有误，重新复核" });

        var ex = await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _corrections.PreviewRevokeAsync(created.Id));

        ex.Code.ShouldBe(AttendanceErrorCodes.CorrectionAlreadyRevoked);
    }

    [Fact]
    public async Task Creating_Recalculates_The_Day_And_Refreshes_That_Employees_Summary()
    {
        await SeedGroupAsync(Employee);
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await _periods.SummarizeAsync("2025-12");
        var before = (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { MaxResultCount = 10 })).Items.Single(s => s.EmployeeId == Employee);

        var created = await _corrections.CreateAsync(Excuse(AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut | AttendanceIssueFlags.Absent));

        var view = await _summaries.GetEmployeeAsync("2025-12", Employee);
        var day = view.Days.Single(d => d.Date == Workday);
        day.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        day.CorrectionId.ShouldBe(created.Id);
        day.RawFigures.ShouldNotBeNull();
        day.RawFigures!.IssueFlags.ShouldNotBe(AttendanceIssueFlags.None);
        day.Corrections.ShouldHaveSingleItem().Id.ShouldBe(created.Id);

        // 没有再点一次「汇总」，落库快照也应跟着这一个人更新
        var after = (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { MaxResultCount = 10 })).Items.Single(s => s.EmployeeId == Employee);
        after.IssueDays.ShouldBe(before.IssueDays - 1);
    }

    [Fact]
    public async Task Listing_Filters_By_Kind_And_Status_And_The_Export_Keeps_Revoked_Rows()
    {
        await SeedGroupAsync(Employee);
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        var excuse = await _corrections.CreateAsync(Excuse(AttendanceIssueFlags.Absent));
        var punch = await _corrections.CreateAsync(new CreateCorrectionInput
        {
            EmployeeId = Employee, Kind = CorrectionKind.AddPunch, PunchAtLocal = new DateTime(2025, 12, 4, 8, 0, 0), Reason = "设备故障漏打卡"
        });
        punch.DateFrom.ShouldBe(new DateOnly(2025, 12, 4));
        await _corrections.RevokeAsync(excuse.Id, new RevokeCorrectionInput { Reason = "判定有误，重新复核" });

        var all = await _corrections.GetListAsync(new GetCorrectionListInput { From = PeriodFrom, To = PeriodTo, MaxResultCount = 10 });
        all.TotalCount.ShouldBe(2);
        all.Items.ShouldAllBe(c => c.WeComAccount == AttendanceTestData.EmployeeAWeComId);
        (await _corrections.GetListAsync(new GetCorrectionListInput { From = PeriodFrom, To = PeriodTo, Kind = CorrectionKind.AddPunch })).TotalCount.ShouldBe(1);
        (await _corrections.GetListAsync(new GetCorrectionListInput { From = PeriodFrom, To = PeriodTo, Status = CorrectionStatus.Revoked })).TotalCount.ShouldBe(1);

        using var stream = (await _corrections.ExportAsync("2025-12")).GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var csv = await reader.ReadToEndAsync();
        csv.ShouldContain("已作废");
        // 与月报各页同一口径：企微账号 + 姓名定位员工，导入不带工号
        csv.TrimStart('\uFEFF').ShouldStartWith("企微账号,姓名,日期起,日期止,");
        csv.ShouldContain("判定有误，重新复核");
        csv.ShouldContain("补打卡");
    }

    [Fact]
    public async Task Employee_Days_Carry_The_Review_Context()
    {
        await SeedGroupAsync(Employee);
        var punch = await PunchAsync(Employee, Workday, "08:00");
        await WithUnitOfWorkAsync(async () =>
        {
            // 企微驳回的单也要落库：复核时 HR 必须看得到「她申请过、为什么被驳」
            var rejected = new Request.LeaveRequest(Guid.NewGuid(), null, Employee, "WC-REJECTED", null)
                .SetDetails(Request.LeaveType.Sick, null, Request.RequestGranularity.HalfDay, Workday, Workday,
                    Request.DayPart.Morning, Request.DayPart.Afternoon, null, null, "1天", 1m, Request.DurationUnit.Days);
            rejected.SetStatus(Request.ImportedRequestStatus.Rejected);
            rejected.SetApprovalInfo(null, null, "看病", null, "部门经理 已驳回：请补病历");
            await GetRequiredService<Request.ILeaveRequestRepository>().InsertAsync(rejected);
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await _corrections.CreateAsync(new CreateCorrectionInput
        {
            EmployeeId = Employee, Kind = CorrectionKind.VoidPunch, PunchId = punch.Id, Reason = "代打卡，作废这张"
        });

        var day = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == Workday);

        var request = day.RequestDetails.ShouldHaveSingleItem();
        request.Status.ShouldBe(Request.ImportedRequestStatus.Rejected);
        request.ApprovalComment.ShouldBe("部门经理 已驳回：请补病历");
        request.Manual.ShouldBeFalse();
        // 企微来的单不给补单时间：它的创建时间只是哪天导入的
        request.CreatedLocal.ShouldBeNull();
        day.Requests.ShouldBeEmpty();
        day.Punches.ShouldHaveSingleItem().Voided.ShouldBeTrue();
        day.Corrections.ShouldHaveSingleItem().Kind.ShouldBe(CorrectionKind.VoidPunch);
    }

    [Fact]
    public async Task Hourly_Leave_Overlapping_An_Outing_Takes_The_Overlap_And_The_Outing_Keeps_The_Rest()
    {
        await SeedGroupAsync(Employee);
        await GetRequiredService<IRequestPolicyAppService>().CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal });
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        var leaveId = Guid.NewGuid(); var outingId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<ILeaveRequestRepository>().InsertAsync(new LeaveRequest(leaveId, null, Employee, "WC-LEAVE", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, Workday, Workday, null, null,
                    LocalTime.ToUtc(Local("14:00"), tz), LocalTime.ToUtc(Local("16:00"), tz), "2小时", 2m, DurationUnit.Hours));
            await GetRequiredService<IOutingRequestRepository>().InsertAsync(new OutingRequest(outingId, null, Employee, "WC-OUTING", null)
                .SetDetails(Workday, Workday, LocalTime.ToUtc(Local("15:00"), tz), LocalTime.ToUtc(Local("17:00"), tz), null, "2小时", 2m, DurationUnit.Hours));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var requests = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == Workday).RequestDetails;

        var leave = requests.Single(r => r.Id == leaveId);
        leave.Granularity.ShouldBe(RequestGranularity.Hourly);
        (leave.StartLocal, leave.EndLocal).ShouldBe((Local("14:00"), Local("16:00")));
        leave.EffectiveMinutes.ShouldBe(120);
        var counted = leave.Overlaps.ShouldHaveSingleItem();
        (counted.OtherRequestId, counted.OtherKind, counted.Counted).ShouldBe((outingId, RequestKind.Outing, true));
        (counted.StartLocal, counted.EndLocal).ShouldBe((Local("15:00"), Local("16:00")));
        var outing = requests.Single(r => r.Id == outingId);
        outing.EffectiveMinutes.ShouldBe(60);
        (outing.Overlaps.ShouldHaveSingleItem().OtherRequestId, outing.Overlaps.Single().Counted).ShouldBe((leaveId, false));
    }

    private static CreateCorrectionInput TimedRequest(RequestKind kind, string startLocal, string endLocal) => new()
    {
        EmployeeId = Employee, Kind = CorrectionKind.AddRequest, DateFrom = Workday, DateTo = Workday,
        RequestKind = kind, LeaveType = kind == RequestKind.Leave ? LeaveType.Personal : null,
        Granularity = RequestGranularity.Hourly, StartLocal = Local(startLocal), EndLocal = Local(endLocal),
        Reason = "企微单漏提，HR 补录"
    };

    private static DateTime Local(string time)
    {
        var parts = time.Split(':');
        return Workday.ToDateTime(new TimeOnly(int.Parse(parts[0]), int.Parse(parts[1])));
    }

    private Task SeedPolicyAsync(RequestKind kind, LeaveType? leaveType, int minimumMinutes, int roundingMinutes, bool deductLunch = true)
        => GetRequiredService<IRequestPolicyAppService>().CreateAsync(new CreateUpdateRequestPolicyDto
        {
            Kind = kind, LeaveType = leaveType, MinimumMinutes = minimumMinutes,
            RoundingMinutes = roundingMinutes, RoundingMode = RoundingMode.Up, DeductLunch = deductLunch
        });

    /// <summary>8:00–17:30 去掉 12:00–13:30 午休是 480 分钟，正好一个标准工作日。</summary>
    [Theory]
    [InlineData("10:00", 120, DurationUnit.Hours, 2)]
    [InlineData("17:30", 480, DurationUnit.Days, 1)]
    public async Task A_Request_Without_A_Duration_Is_Reported_And_Stored_In_Hours_Below_One_Workday_And_In_Days_From_One(
        string endLocal, int appliedMinutes, DurationUnit unit, int duration)
    {
        await SeedGroupAsync(Employee);
        await SeedPolicyAsync(RequestKind.Leave, LeaveType.Personal, minimumMinutes: 0, roundingMinutes: 0);
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var preview = await _corrections.PreviewAsync(TimedRequest(RequestKind.Leave, "08:00", endLocal));
        preview.TotalAppliedMinutes.ShouldBe(appliedMinutes);
        preview.SuggestedUnit.ShouldBe(unit);
        preview.SuggestedDuration.ShouldBe((decimal)duration);

        var created = await _corrections.CreateAsync(TimedRequest(RequestKind.Leave, "08:00", endLocal));
        var leave = await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().FindAsync(created.DerivedRequestId!.Value));
        leave!.StatedDuration.ShouldBe((decimal)duration);
        leave.StatedUnit.ShouldBe(unit);
    }

    [Fact]
    public async Task A_Request_Added_By_HR_Says_When_It_Was_Added()
    {
        await SeedGroupAsync(Employee);
        await SeedPolicyAsync(RequestKind.Leave, LeaveType.Personal, minimumMinutes: 0, roundingMinutes: 0);
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        await _corrections.CreateAsync(TimedRequest(RequestKind.Leave, "08:00", "17:30"));

        // 月报上多出来的假要能追到是系统里补的、什么时候补的，不然分不清是企微来的还是人工的
        var request = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Requests.ShouldHaveSingleItem();
        request.Manual.ShouldBeTrue();
        request.CreatedLocal.ShouldNotBeNull();
    }

    [Fact]
    public async Task Employee_Days_Mark_Punches_Superseded_By_A_Calibration()
    {
        await SeedGroupAsync(Employee);
        var repo = GetRequiredService<IPunchRecordRepository>();
        PunchRecord P(string t, PunchType side, WeComPunchMark mark)
            => new PunchRecord(Guid.NewGuid(), null, Employee, Utc(Workday, t), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|{t}", null, null).SetWeComMarks(side, mark);
        await WithUnitOfWorkAsync(async () =>
        {
            await repo.InsertAsync(P("08:00", PunchType.CheckIn, WeComPunchMark.None));
            await repo.InsertAsync(P("17:10", PunchType.CheckOut, WeComPunchMark.Invalid));
            await repo.InsertAsync(P("17:30", PunchType.CheckOut, WeComPunchMark.Calibrated));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var day = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == Workday);

        day.Punches.Count.ShouldBe(3);
        day.Punches.Single(p => p.WeComMark == WeComPunchMark.Invalid).Superseded.ShouldBeTrue();
        day.Punches.Single(p => p.WeComMark == WeComPunchMark.Calibrated).Superseded.ShouldBeFalse();
        day.Punches.Single(p => p.WeComMark == WeComPunchMark.None).Superseded.ShouldBeFalse();
        day.Warnings.ShouldContain(WarningCodes.CalibrationSuperseded);
    }

    [Fact]
    public async Task Employee_Days_Report_Each_Punch_Side()
    {
        await SeedGroupAsync(Employee);
        var punches = GetRequiredService<IPunchRecordRepository>();
        var wecom = new PunchRecord(Guid.NewGuid(), null, Employee, Utc(Workday, "08:00"), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|wecom", null, null)
            .SetWeComMarks(PunchType.CheckIn, WeComPunchMark.None);
        var makeup = new PunchRecord(Guid.NewGuid(), null, Employee, Utc(Workday, "17:30"), PunchSource.Makeup, PunchKind.Normal, $"{Employee:N}|makeup", null, null);
        var manual = new PunchRecord(Guid.NewGuid(), null, Employee, Utc(Workday, "12:00"), PunchSource.Manual, PunchKind.Normal, $"{Employee:N}|manual", null, null);
        await WithUnitOfWorkAsync(async () =>
        {
            await punches.InsertAsync(wecom);
            await punches.InsertAsync(makeup);
            await punches.InsertAsync(manual);
            await GetRequiredService<IMakeupRequestRepository>().InsertAsync(
                new MakeupRequest(Guid.NewGuid(), null, Employee, $"{Employee:N}|makeup-request", null)
                    .SetDetails(Workday, PunchType.CheckOut, null, Utc(Workday, "17:30")).LinkPunch(makeup.Id));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var day = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == Workday);

        day.Punches.Single(p => p.Source == PunchSource.WeCom).Side.ShouldBe(PunchType.CheckIn);
        day.Punches.Single(p => p.Source == PunchSource.Makeup).Side.ShouldBe(PunchType.CheckOut);
        day.Punches.Single(p => p.Source == PunchSource.Manual).Side.ShouldBeNull();
    }

    [Fact]
    public async Task Employee_Days_List_Every_Punch_Of_The_Day_Before_And_After_Outside_The_Days_Window()
    {
        await SeedGroupAsync(Employee);
        var repo = GetRequiredService<IPunchRecordRepository>();
        PunchRecord P(DateOnly date, string t) => new PunchRecord(Guid.NewGuid(), null, Employee, Utc(date, t), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|gap|{date}|{t}", null, null)
            .SetWeComMarks(PunchType.CheckIn, WeComPunchMark.None);
        await WithUnitOfWorkAsync(async () =>
        {
            await repo.InsertAsync(P(Workday.AddDays(-1), "22:00"));
            await repo.InsertAsync(P(Workday, "08:00"));
            await repo.InsertAsync(P(Workday, "23:00"));
            // 落在后一天自己的窗口里，这天照样列出
            await repo.InsertAsync(P(Workday.AddDays(1), "09:00"));
            await repo.InsertAsync(P(Workday.AddDays(2), "09:00"));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var day = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == Workday);

        day.Punches.ShouldHaveSingleItem().AtLocal.Hour.ShouldBe(8);
        day.NearbyPunches.Select(p => (DateOnly.FromDateTime(p.AtLocal), p.AtLocal.Hour))
            .ShouldBe(new[] { (Workday.AddDays(-1), 22), (Workday, 23), (Workday.AddDays(1), 9) });
        day.NearbyPunches[1].Side.ShouldBe(PunchType.CheckIn);
    }

    [Fact]
    public async Task Employee_Days_Label_A_Workday_Shift_That_Runs_Past_Midnight_As_Day_When_The_Schedule_Is_A_Day_Shift()
    {
        await SeedGroupAsync(Employee);
        DateOnly overtimeDay = Workday, nextDay = new(2025, 12, 4);
        var repo = GetRequiredService<IPunchRecordRepository>();
        PunchRecord P(DateOnly date, string t, PunchType side) => new PunchRecord(Guid.NewGuid(), null, Employee, Utc(date, t), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|{date:MMdd}|{t}", null, null)
            .SetWeComMarks(side, WeComPunchMark.None);
        await WithUnitOfWorkAsync(async () =>
        {
            await repo.InsertAsync(P(overtimeDay, "08:55", PunchType.CheckIn));
            await repo.InsertAsync(P(nextDay, "01:39", PunchType.CheckOut));
            await repo.InsertAsync(P(nextDay, "08:56", PunchType.CheckIn));
            await repo.InsertAsync(P(nextDay, "17:35", PunchType.CheckOut));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var days = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days;

        var first = days.Single(d => d.Date == overtimeDay).ActualShift!;
        first.Label.ShouldBe(ActualShiftLabel.Day);
        first.StartLocal.ShouldBe("08:55");
        first.EndLocal.ShouldBe("01:39");
        first.EndDayOffset.ShouldBe(1);
        var second = days.Single(d => d.Date == nextDay).ActualShift!;
        second.Label.ShouldBe(ActualShiftLabel.Day);
        second.StartLocal.ShouldBe("08:56");
        second.EndDayOffset.ShouldBe(0);
    }

    [Fact]
    public async Task Employee_Days_Show_The_Punches_The_Calculation_Used_When_WeCom_Marked_Both_As_Check_In()
    {
        await SeedGroupAsync(Employee);
        var repo = GetRequiredService<IPunchRecordRepository>();
        PunchRecord P(string t) => new PunchRecord(Guid.NewGuid(), null, Employee, Utc(Workday, t), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|{Workday:MMdd}|{t}", null, null)
            .SetWeComMarks(PunchType.CheckIn, WeComPunchMark.None);
        await WithUnitOfWorkAsync(async () =>
        {
            await repo.InsertAsync(P("08:37"));
            await repo.InsertAsync(P("17:29"));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var shift = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == Workday).ActualShift!;

        shift.Label.ShouldBe(ActualShiftLabel.Day);
        shift.StartLocal.ShouldBe("08:37");
        shift.EndLocal.ShouldBe("17:29");
        shift.Unpaired.ShouldBeEmpty();
    }

    [Fact]
    public async Task Employee_Days_Pair_The_Last_Evening_Of_The_Period_With_The_Next_Mornings_Check_Out()
    {
        await SeedGroupAsync(Employee);
        DateOnly lastDay = PeriodTo, nextMonth = PeriodTo.AddDays(1);
        var repo = GetRequiredService<IPunchRecordRepository>();
        PunchRecord P(DateOnly date, string t, PunchType side) => new PunchRecord(Guid.NewGuid(), null, Employee, Utc(date, t), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|{date:MMdd}|{t}", null, null)
            .SetWeComMarks(side, WeComPunchMark.None);
        await WithUnitOfWorkAsync(async () =>
        {
            await repo.InsertAsync(P(lastDay, "19:40", PunchType.CheckIn));
            await repo.InsertAsync(P(nextMonth, "08:07", PunchType.CheckOut));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var day = (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == lastDay);

        day.ActualShift!.Label.ShouldBe(ActualShiftLabel.Night);
        (day.ActualShift.StartLocal, day.ActualShift.EndLocal, day.ActualShift.EndDayOffset).ShouldBe(("19:40", "08:07", 1));
        day.ActualShift.Unpaired.ShouldBeEmpty();
    }

    [Fact]
    public async Task Voiding_A_Punch_Recalculates_The_Next_Day_Whose_Pairing_It_Changes()
    {
        await SeedGroupAsync(Employee);
        DateOnly evening = Workday, nextDay = new(2025, 12, 4);
        var repo = GetRequiredService<IPunchRecordRepository>();
        var checkIn = new PunchRecord(Guid.NewGuid(), null, Employee, Utc(evening, "19:40"), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|{evening:MMdd}|19:40", null, null)
            .SetWeComMarks(PunchType.CheckIn, WeComPunchMark.None);
        await WithUnitOfWorkAsync(async () =>
        {
            await repo.InsertAsync(checkIn);
            await repo.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Employee, Utc(nextDay, "08:07"), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|{nextDay:MMdd}|08:07", null, null)
                .SetWeComMarks(PunchType.CheckOut, WeComPunchMark.None));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        // 次日 08:07 这张下班卡被挑作上班卡，它和前一晚 19:40 配成对：排白打夜
        (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == nextDay).IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeTrue();

        await _corrections.CreateAsync(new CreateCorrectionInput { EmployeeId = Employee, Kind = CorrectionKind.VoidPunch, PunchId = checkIn.Id, Reason = "代打卡，作废这张" });

        // 作废前一晚的上班卡后，08:07 配不上对，次日不再判班次与打卡不符
        (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == nextDay).IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
    }

    private static readonly DateOnly NoPunchDay = new(2025, 12, 3);
    private static readonly DateOnly CheckInOnlyDay = new(2025, 12, 4);
    private static readonly DateOnly CorrectedDay = new(2025, 12, 5);

    /// <summary>12 月工作日都打满上下班卡，只留三天出问题：整天没卡、只有上班卡，以及整天没卡但已补过一张上班卡。</summary>
    private async Task SeedThreeIssueDaysAsync()
    {
        await SeedGroupAsync(Employee);
        for (var date = PeriodFrom; date <= PeriodTo; date = date.AddDays(1))
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            if (date == NoPunchDay || date == CorrectedDay) continue;
            await PunchAsync(Employee, date, "08:00");
            if (date != CheckInOnlyDay) await PunchAsync(Employee, date, "17:30");
        }
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await _corrections.CreateAsync(new CreateCorrectionInput
        {
            EmployeeId = Employee, Kind = CorrectionKind.AddPunch, PunchAtLocal = CorrectedDay.ToDateTime(new TimeOnly(8, 0)), Reason = "设备故障漏打卡"
        });
    }

    private static ConfirmDaysInput ConfirmInput(params DateOnly[] dates) => new()
    {
        EmployeeId = Employee, PeriodCode = "2025-12", Dates = dates.Length == 0 ? null : dates.ToList(), Reason = "已核对打卡记录，确认无误"
    };

    [Fact]
    public async Task Confirm_Previews_Skip_Reasons_Confirms_The_Rest_And_Leaves_The_Figures_Alone()
    {
        await SeedThreeIssueDaysAsync();
        var issues = GetRequiredService<IIssueAppService>();

        var whole = await _corrections.PreviewConfirmAsync(ConfirmInput());
        whole.Confirmable.Select(d => d.Date).ShouldBe(new[] { NoPunchDay, CheckInOnlyDay });
        whole.Confirmable.Single(d => d.Date == CheckInOnlyDay).Verdict.ShouldBe("缺下班卡");
        var skipped = whole.Skipped.ShouldHaveSingleItem();
        (skipped.Date, skipped.Reason).ShouldBe((CorrectedDay, ConfirmSkipReason.Corrected));

        await _corrections.ConfirmAsync(ConfirmInput(NoPunchDay));
        var named = await _corrections.PreviewConfirmAsync(ConfirmInput(
            new DateOnly(2025, 12, 1), CorrectedDay, NoPunchDay, new DateOnly(2025, 11, 28), CheckInOnlyDay));
        named.Confirmable.ShouldHaveSingleItem().Date.ShouldBe(CheckInOnlyDay);
        named.Skipped.ToDictionary(d => d.Date, d => d.Reason).ShouldBe(new Dictionary<DateOnly, ConfirmSkipReason>
        {
            [new DateOnly(2025, 12, 1)] = ConfirmSkipReason.NoIssue,
            [CorrectedDay] = ConfirmSkipReason.Corrected,
            [NoPunchDay] = ConfirmSkipReason.Confirmed,
            [new DateOnly(2025, 11, 28)] = ConfirmSkipReason.OutsidePeriod
        }, ignoreOrder: true);

        var result = await _corrections.ConfirmAsync(ConfirmInput());
        result.ConfirmedCount.ShouldBe(1);
        result.Dates.ShouldBe(new[] { CheckInOnlyDay });
        (await issues.GetListAsync(UnreviewedIssues())).TotalCount.ShouldBe(0);
        var confirms = await _corrections.GetListAsync(new GetCorrectionListInput { From = PeriodFrom, To = PeriodTo, Kind = CorrectionKind.Confirm, MaxResultCount = 10 });
        confirms.TotalCount.ShouldBe(2);
        confirms.Items.Single(c => c.DateFrom == CheckInOnlyDay).Detail!.ShouldContain("缺下班卡");

        // 作废确认只改复核状态，不改判定
        var revokePreview = await _corrections.PreviewRevokeAsync((await ConfirmationOnAsync(CheckInOnlyDay)).Id);
        revokePreview.ReviewOnly.ShouldBeTrue();
        var day = revokePreview.Days.ShouldHaveSingleItem();
        day.Date.ShouldBe(CheckInOnlyDay);
        day.Before.ShouldBeEquivalentTo(day.After);
        day.Changed.ShouldBeFalse();
        day.Before.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut);

        (await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _corrections.ConfirmAsync(ConfirmInput(CorrectedDay))))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionNothingToConfirm);
    }

    [Fact]
    public async Task Confirming_And_Revoking_Confirmations_Reject_A_Closed_Period()
    {
        await SeedThreeIssueDaysAsync();
        await _corrections.ConfirmAsync(ConfirmInput(NoPunchDay));
        await _periods.CloseAsync("2025-12");

        (await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _corrections.PreviewConfirmAsync(ConfirmInput())))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionPeriodClosed);
        (await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _corrections.ConfirmAsync(ConfirmInput())))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionPeriodClosed);
        (await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _corrections.PreviewRevokeConfirmationsAsync(RevokeInput())))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionPeriodClosed);
        (await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _corrections.RevokeConfirmationsAsync(RevokeInput())))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionPeriodClosed);
        (await _corrections.GetListAsync(new GetCorrectionListInput { From = PeriodFrom, To = PeriodTo, Kind = CorrectionKind.Confirm, Status = CorrectionStatus.Active })).TotalCount.ShouldBe(1);
    }

    private static ConfirmDaysInput RevokeInput(params DateOnly[] dates)
    {
        var input = ConfirmInput(dates);
        input.Reason = "确认有误，重新复核";
        return input;
    }

    private static GetIssueListInput UnreviewedIssues() => new() { From = PeriodFrom, To = PeriodTo, EmployeeId = Employee, Reviewed = false, MaxResultCount = 50 };

    private async Task<CorrectionDto> ConfirmationOnAsync(DateOnly date)
        => (await _corrections.GetListAsync(new GetCorrectionListInput { From = date, To = date, Kind = CorrectionKind.Confirm, Status = CorrectionStatus.Active })).Items.Single();

    [Fact]
    public async Task Revoking_Confirmations_Previews_Confirmers_And_Skip_Reasons_And_Rechecks_At_Execute()
    {
        await SeedThreeIssueDaysAsync();
        var operatorPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(AbpClaimTypes.UserId, AttendanceTestData.CurrentUserId.ToString()) }, "Test"));
        using (GetRequiredService<ICurrentPrincipalAccessor>().Change(operatorPrincipal))
        {
            await _corrections.ConfirmAsync(ConfirmInput(NoPunchDay));
        }

        var named = await _corrections.PreviewRevokeConfirmationsAsync(RevokeInput(NoPunchDay, CheckInOnlyDay, new DateOnly(2025, 11, 28)));
        named.Revocable.ShouldHaveSingleItem().Date.ShouldBe(NoPunchDay);
        named.Skipped.ToDictionary(d => d.Date, d => d.Reason).ShouldBe(new Dictionary<DateOnly, RevokeConfirmSkipReason>
        {
            [CheckInOnlyDay] = RevokeConfirmSkipReason.NotConfirmed,
            [new DateOnly(2025, 11, 28)] = RevokeConfirmSkipReason.OutsidePeriod
        }, ignoreOrder: true);

        // 默认身份 admin 在用户查找里查不到，等同确认人账号已被删除
        await _corrections.ConfirmAsync(ConfirmInput(CheckInOnlyDay));
        var whole = await _corrections.PreviewRevokeConfirmationsAsync(RevokeInput());
        whole.Revocable.Count.ShouldBe(2);
        whole.Skipped.ShouldBeEmpty();
        var known = whole.Revocable.Single(d => d.Date == NoPunchDay);
        known.ConfirmedByName.ShouldBe(AttendanceTestData.CurrentUserName);
        known.ConfirmedAtUtc.ShouldBe((await ConfirmationOnAsync(NoPunchDay)).CreationTime);
        var unknown = whole.Revocable.Single(d => d.Date == CheckInOnlyDay);
        unknown.ConfirmedByName.ShouldBeNull();
        unknown.Verdict.ShouldBe("缺下班卡");
        unknown.CorrectionId.ShouldBe((await ConfirmationOnAsync(CheckInOnlyDay)).Id);

        // 预览之后有人单条作废了一天：执行时按当下重新判定
        await _corrections.RevokeAsync((await ConfirmationOnAsync(NoPunchDay)).Id, new RevokeCorrectionInput { Reason = "判定有误，重新复核" });
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        var result = await _corrections.RevokeConfirmationsAsync(RevokeInput());
        result.RevokedCount.ShouldBe(1);
        result.Dates.ShouldBe(new[] { CheckInOnlyDay });
        (await GetRequiredService<IIssueAppService>().GetListAsync(UnreviewedIssues())).TotalCount.ShouldBe(2);
        capture.Captured.OfType<RecalculateAfterCorrectionArgs>().ShouldBeEmpty();
        (await _corrections.GetListAsync(new GetCorrectionListInput { From = PeriodFrom, To = PeriodTo, Kind = CorrectionKind.Confirm, Status = CorrectionStatus.Revoked })).TotalCount.ShouldBe(2);

        (await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _corrections.RevokeConfirmationsAsync(RevokeInput())))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionNothingToRevoke);
    }

    [Fact]
    public async Task RevokeConfirmations_Leaves_Other_Kinds_Active()
    {
        await SeedThreeIssueDaysAsync();
        // 已补卡的日子本不能再确认，这里直接插入一条生效确认，造出「同一天既有补卡又有确认」
        var confirm = new AttendanceCorrection(Guid.NewGuid(), null, Employee, CorrectedDay, CorrectedDay,
            ConfirmPayload.From(DayFigures.Empty with { IssueFlags = AttendanceIssueFlags.MissingCheckOut }), "已核对打卡记录，确认无误");
        await WithUnitOfWorkAsync(() => GetRequiredService<ICorrectionRepository>().InsertAsync(confirm));

        var result = await _corrections.RevokeConfirmationsAsync(RevokeInput());

        result.Dates.ShouldBe(new[] { CorrectedDay });
        var onDay = await _corrections.GetListAsync(new GetCorrectionListInput { From = CorrectedDay, To = CorrectedDay, MaxResultCount = 10 });
        onDay.Items.Single(c => c.Kind == CorrectionKind.Confirm).Status.ShouldBe(CorrectionStatus.Revoked);
        onDay.Items.Single(c => c.Kind == CorrectionKind.AddPunch).Status.ShouldBe(CorrectionStatus.Active);
    }

    [Fact]
    public async Task RevokeConfirmations_Rejects_Short_Reason()
    {
        await SeedThreeIssueDaysAsync();
        await _corrections.ConfirmAsync(ConfirmInput());
        var input = RevokeInput();
        input.Reason = "好";

        var ex = await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _corrections.RevokeConfirmationsAsync(input));

        ex.Code.ShouldBe(AttendanceErrorCodes.CorrectionReasonTooShort);
        (await _corrections.GetListAsync(new GetCorrectionListInput { From = PeriodFrom, To = PeriodTo, Kind = CorrectionKind.Confirm, Status = CorrectionStatus.Active })).TotalCount.ShouldBe(2);
    }
}
