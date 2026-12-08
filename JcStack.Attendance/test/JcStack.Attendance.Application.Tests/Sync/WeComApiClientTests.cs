using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComApiClientTests
{
    private const string Secret = "secret-for-tests";

    private static readonly WeComConnection Connection = new("corp-1", Secret, new DateOnly(2026, 6, 28));

    private static readonly DateTime From = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

    private static string Token(string token = "tok-1") =>
        $$"""{"errcode":0,"errmsg":"ok","access_token":"{{token}}","expires_in":7200}""";

    private const string MembersJson =
        """{"errcode":0,"errmsg":"ok","userlist":[{"userid":"u001","name":"甲","department":[1]},{"userid":"u002","name":"乙","department":[1,2]}]}""";

    [Fact]
    public async Task Token_is_cached_per_credentials()
    {
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("user/simplelist", (_, _) => MembersJson);
        var client = CreateClient(handler);

        await client.GetMembersAsync(Connection);
        await client.GetMembersAsync(Connection);
        handler.Calls("gettoken").ShouldBe(1);

        await client.GetMembersAsync(Connection with { AppSecret = "other" });
        handler.Calls("gettoken").ShouldBe(2);
    }

    [Fact]
    public async Task Token_inside_safety_margin_is_fetched_again()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => """{"errcode":0,"access_token":"tok-1","expires_in":300}""")
            .On("user/simplelist", (_, _) => MembersJson);
        var client = CreateClient(handler);

        await client.GetMembersAsync(Connection);
        await client.GetMembersAsync(Connection);

        handler.Calls("gettoken").ShouldBe(2);
    }

    [Theory]
    [InlineData(40014)]
    [InlineData(42001)]
    public async Task Expired_token_is_refetched_and_the_call_retried_once(int errcode)
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, n) => Token($"tok-{n}"))
            .On("user/simplelist", (query, _) => query.Contains("access_token=tok-1")
                ? $$"""{"errcode":{{errcode}},"errmsg":"invalid token"}"""
                : MembersJson);

        var members = await CreateClient(handler).GetMembersAsync(Connection);

        members.Select(m => m.UserId).ShouldBe(["u001", "u002"]);
        handler.Calls("gettoken").ShouldBe(2);
        handler.Calls("user/simplelist").ShouldBe(2);
    }

    [Fact]
    public async Task Persistently_invalid_token_fails_after_one_retry()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, n) => Token($"tok-{n}"))
            .On("user/simplelist", (_, _) => """{"errcode":42001,"errmsg":"access_token expired"}""");

        var ex = await Should.ThrowAsync<BusinessException>(() => CreateClient(handler).GetMembersAsync(Connection));

        ex.Code.ShouldBe(AttendanceErrorCodes.WeComRequestFailed);
        handler.Calls("user/simplelist").ShouldBe(2);
    }

    [Fact]
    public async Task Members_keep_only_userid_and_name()
    {
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("user/simplelist", (_, _) => MembersJson);

        var members = await CreateClient(handler).GetMembersAsync(Connection);

        members.ShouldBe([new WeComMember("u001", "甲"), new WeComMember("u002", "乙")]);
    }

    [Fact]
    public async Task Approval_numbers_page_until_the_cursor_is_empty()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("oa/getapprovalinfo", (body, _) => Json(body, "new_cursor") switch
            {
                "" => """{"errcode":0,"sp_no_list":["s1","s2"],"new_next_cursor":"c2"}""",
                "c2" => """{"errcode":0,"sp_no_list":["s3"],"new_next_cursor":"c3"}""",
                _ => """{"errcode":0,"sp_no_list":["s4"],"new_next_cursor":""}"""
            });

        var numbers = await CreateClient(handler).ListApprovalNumbersAsync(Connection, From, From.AddDays(30), 1, null);

        numbers.ShouldBe(["s1", "s2", "s3", "s4"]);
        handler.Bodies("oa/getapprovalinfo").Count.ShouldBe(3);
    }

    [Fact]
    public async Task Approval_list_filters_by_record_type_and_optional_creator()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("oa/getapprovalinfo", (_, _) => """{"errcode":0,"sp_no_list":[]}""");
        var client = CreateClient(handler);

        await client.ListApprovalNumbersAsync(Connection, From, From.AddDays(10), 3, null);
        await client.ListApprovalNumbersAsync(Connection, From, From.AddDays(10), 4, "u001");

        var bodies = handler.Bodies("oa/getapprovalinfo");
        Filters(bodies[0]).ShouldBe([("record_type", "3")]);
        Filters(bodies[1]).ShouldBe([("record_type", "4"), ("creator", "u001")]);
        JsonDocument.Parse(bodies[0]).RootElement.GetProperty("size").GetInt32().ShouldBe(100);
    }

    [Fact]
    public async Task Approval_detail_reads_controls_flow_notifyees_and_comments()
    {
        const string detail = """
            {"errcode":0,"errmsg":"ok","info":{
              "sp_no":"s1","sp_status":2,"apply_time":1788220800,"applyer":{"userid":"u001"},
              "sp_record":[
                {"details":[
                  {"approver":{"userid":"u010"},"sp_status":4,"speech":"","sptime":1788224400},
                  {"approver":{"userid":"u011"},"sp_status":1,"speech":"","sptime":0}]},
                {"details":[{"approver":{"userid":"u012"},"sp_status":2,"speech":"同意","sptime":1788228000}]}],
              "notifyer":[{"userid":"u020"},{"userid":"u021"}],
              "comments":[
                {"commentUserInfo":{"userid":"u030"},"commenttime":1788229000,"commentcontent":"已确认","media_id":["m1","m2"]},
                {"commentUserInfo":{"userid":"u031"},"commenttime":1788229100,"commentcontent":"","media_id":[]}],
              "apply_data":{"contents":[
                {"control":"Textarea","id":"Textarea-1","title":[{"text":"Reason","lang":"en"},{"text":"事由","lang":"zh_CN"}],"value":{"text":"  家中有事  "}},
                {"control":"Text","id":"Text-2","title":[{"text":"备注","lang":"zh_CN"}],"value":{"text":""}},
                {"control":"Selector","id":"Selector-3","title":[{"text":"类别","lang":"zh_CN"}],"value":{"selector":{"type":"multi","options":[
                  {"key":"1","value":[{"text":"A option","lang":"en"},{"text":"甲类","lang":"zh_CN"}]},
                  {"key":"2","value":[{"text":"乙类","lang":"zh_CN"}]}]}}},
                {"control":"Money","id":"Money-4","title":[{"text":"金额","lang":"zh_CN"}],"value":{"new_money":"12"}},
                {"control":"Vacation","value":{"vacation":{
                  "selector":{"type":"single","options":[{"key":"1","value":[{"text":"年假","lang":"zh_CN"}]}]},
                  "attendance":{"date_range":{"type":"halfday","new_begin":1788238800,"new_end":1788252000,"new_duration":43200}}}}},
                {"control":"Attendance","value":{"attendance":{"type":4,
                  "date_range":{"type":"hour","new_begin":1788238800,"new_end":1788242400,"new_duration":3600}}}},
                {"control":"PunchCorrection","value":{"punch_correction":{"state":"下班-未打卡","time":1788260400,"date":0,"version":1,"daymonthyear":1788192000}}}]}}}
            """;
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("oa/getapprovaldetail", (_, _) => detail);

        var lookup = await CreateClient(handler).GetApprovalAsync(Connection, "s1");

        lookup.ErrCode.ShouldBe(0);
        var approval = lookup.Approval.ShouldNotBeNull();
        approval.SpNo.ShouldBe("s1");
        approval.Status.ShouldBe(2);
        approval.ApplicantUserId.ShouldBe("u001");
        approval.ApplyTimeUtc.ShouldBe(Utc(1788220800));
        approval.CompletedAtUtc.ShouldBe(Utc(1788228000));
        approval.Vacation.ShouldBe(new WeComVacation("年假",
            new WeComDateRange("halfday", Utc(1788238800), Utc(1788252000), 43200)));
        approval.Attendance.ShouldBe(new WeComAttendanceControl(4,
            new WeComDateRange("hour", Utc(1788238800), Utc(1788242400), 3600)));
        approval.PunchCorrection.ShouldBe(new WeComPunchCorrection("下班-未打卡", Utc(1788260400), Utc(1788192000)));

        var extras = approval.Extras.ShouldNotBeNull();
        extras.Controls.ShouldBe([
            new WeComApprovalControl("Textarea-1", "Textarea", "事由", "家中有事"),
            new WeComApprovalControl("Text-2", "Text", "备注", null),
            new WeComApprovalControl("Selector-3", "Selector", "类别", "甲类、乙类")]);
        // 转审（4）有处理时间，收；没有处理时间的待办节点不收；空意见存 null
        extras.Actions.ShouldBe([
            new WeComApprovalAction("u010", 4, null, Utc(1788224400)),
            new WeComApprovalAction("u012", 2, "同意", Utc(1788228000))]);
        extras.Notifyees.ShouldBe(["u020", "u021"]);
        extras.Comments.ShouldBe([
            new WeComApprovalComment("u030", Utc(1788229000), "已确认", 2),
            new WeComApprovalComment("u031", Utc(1788229100), null, 0)]);
    }

    [Fact]
    public async Task Punch_correction_without_a_slot_or_day_is_still_read()
    {
        // 真实单据里有补卡类型为空串、旧版控件没有 daymonthyear 的
        const string detail = """
            {"errcode":0,"info":{"sp_no":"s3","sp_status":2,"apply_time":1788220800,"applyer":{"userid":"u003"},
              "apply_data":{"contents":[{"control":"PunchCorrection","value":{"punch_correction":{"state":"","time":1788260400}}}]}}}
            """;
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("oa/getapprovaldetail", (_, _) => detail);

        var approval = (await CreateClient(handler).GetApprovalAsync(Connection, "s3")).Approval.ShouldNotBeNull();

        approval.PunchCorrection.ShouldBe(new WeComPunchCorrection(null, Utc(1788260400), null));
    }

    [Fact]
    public async Task Approval_without_handling_time_or_controls_leaves_them_empty()
    {
        const string detail = """
            {"errcode":0,"info":{"sp_no":"s2","sp_status":1,"apply_time":1788220800,"applyer":{"userid":"u002"},
              "sp_record":[{"details":[{"sptime":0}]}],"apply_data":{"contents":[]}}}
            """;
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("oa/getapprovaldetail", (_, _) => detail);

        var approval = (await CreateClient(handler).GetApprovalAsync(Connection, "s2")).Approval.ShouldNotBeNull();

        approval.CompletedAtUtc.ShouldBeNull();
        approval.Vacation.ShouldBeNull();
        approval.Attendance.ShouldBeNull();
        approval.PunchCorrection.ShouldBeNull();
        var extras = approval.Extras.ShouldNotBeNull();
        extras.Controls.ShouldBeEmpty();
        extras.Actions.ShouldBeEmpty();
        extras.Notifyees.ShouldBeEmpty();
        extras.Comments.ShouldBeEmpty();
    }

    [Fact]
    public async Task Approval_detail_error_is_returned_not_thrown()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("oa/getapprovaldetail", (_, _) => """{"errcode":301025,"errmsg":"approval not found"}""");

        var lookup = await CreateClient(handler).GetApprovalAsync(Connection, "gone");

        lookup.Approval.ShouldBeNull();
        lookup.ErrCode.ShouldBe(301025);
        lookup.ErrMsg.ShouldBe("approval not found");
    }

    [Fact]
    public async Task Punches_convert_timestamps_and_treat_zero_schedule_as_missing()
    {
        const string response = """
            {"errcode":0,"checkindata":[
              {"userid":"u001","groupname":"总部","groupid":114,"checkin_type":"上班打卡","exception_type":"","checkin_time":1788220860,"sch_checkin_time":1788220800},
              {"userid":"u001","groupname":"总部","groupid":114,"checkin_type":"外出打卡","exception_type":"时间异常","checkin_time":1788230000,"sch_checkin_time":0}]}
            """;
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("checkin/getcheckindata", (_, _) => response);

        var punches = await CreateClient(handler).GetPunchesAsync(Connection, ["u001"], From, From.AddDays(1));

        punches.ShouldBe(
        [
            new WeComPunch("u001", 114, "总部", "上班打卡", "", Utc(1788220860), Utc(1788220800)),
            new WeComPunch("u001", 114, "总部", "外出打卡", "时间异常", Utc(1788230000), null)
        ]);
        var body = JsonDocument.Parse(handler.Bodies("checkin/getcheckindata").Single()).RootElement;
        body.GetProperty("opencheckindatatype").GetInt32().ShouldBe(3);
        body.GetProperty("starttime").GetInt64().ShouldBe(new DateTimeOffset(From).ToUnixTimeSeconds());
        body.GetProperty("useridlist").EnumerateArray().Select(e => e.GetString()).ShouldBe(["u001"]);
    }

    [Fact]
    public async Task Single_deleted_member_returns_no_punches_and_a_rejected_batch_is_retried_one_by_one()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("checkin/getcheckindata", (_, _) => """{"errcode":301023,"errmsg":"member deleted"}""");
        var client = CreateClient(handler);

        (await client.GetPunchesAsync(Connection, ["u001"], From, From.AddDays(1))).ShouldBeEmpty();
        handler.Calls("checkin/getcheckindata").ShouldBe(1);
        (await client.GetPunchesAsync(Connection, ["u001", "u002"], From, From.AddDays(1))).ShouldBeEmpty();
        handler.Calls("checkin/getcheckindata").ShouldBe(4);
    }

    private static string OnlyUser(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("useridlist").EnumerateArray().Single().GetString()!;

    [Fact]
    public async Task Accounts_the_punch_api_rejects_one_by_one_are_gone()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("checkin/getcheckindata", (body, _) => OnlyUser(body) == "b"
                ? """{"errcode":301023,"errmsg":"member deleted"}"""
                : """{"errcode":0,"checkindata":[]}""");

        var gone = await CreateClient(handler).FindGoneAccountsAsync(Connection, ["a", "b", "c"], From, From.AddDays(1));

        gone.ShouldBe(["b"]);
        handler.Bodies("checkin/getcheckindata").Select(OnlyUser).ShouldBe(["a", "b", "c"]);
    }

    [Theory]
    [InlineData(60020)]
    [InlineData(45033)]
    [InlineData(-1)]
    public async Task Other_errors_never_count_as_gone(int errcode)
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("checkin/getcheckindata", (_, _) => $$"""{"errcode":{{errcode}},"errmsg":"refused"}""");

        var ex = await Should.ThrowAsync<BusinessException>(() => CreateClient(handler).FindGoneAccountsAsync(Connection, ["acct-x"], From, From.AddDays(1)));

        ex.Code.ShouldBe(AttendanceErrorCodes.WeComRequestFailed);
        ex.Data["Detail"]!.ToString()!.ShouldContain("acct-x");
    }

    [Fact]
    public async Task A_batch_rejected_as_a_whole_still_returns_the_others_punches()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("checkin/getcheckindata", (body, _) => JsonDocument.Parse(body).RootElement.GetProperty("useridlist").EnumerateArray().Select(e => e.GetString()).SequenceEqual(["a"])
                ? """{"errcode":0,"checkindata":[{"userid":"a","checkin_type":"上班打卡","checkin_time":1756692000}]}"""
                : """{"errcode":301023,"errmsg":"member deleted"}""");

        var punches = await CreateClient(handler).GetPunchesAsync(Connection, ["a", "b"], From, From.AddDays(1));

        punches.Select(p => p.UserId).ShouldBe(["a"]);
    }

    [Fact]
    public async Task Single_deleted_member_returns_no_day_rules_and_a_rejected_batch_is_retried_one_by_one()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("checkin/getcheckin_daydata", (_, _) => """{"errcode":301023,"errmsg":"member deleted"}""");
        var client = CreateClient(handler);

        (await client.GetDayRulesAsync(Connection, ["u001"], From, From.AddDays(1))).ShouldBeEmpty();
        (await client.GetDayRulesAsync(Connection, ["u001", "u002"], From, From.AddDays(1))).ShouldBeEmpty();
        handler.Calls("checkin/getcheckin_daydata").ShouldBe(4);
    }

    [Fact]
    public async Task Day_rules_read_account_date_group_and_shift_segments()
    {
        const string response = """
            {"errcode":0,"datas":[{"base_info":{"date":1788220800,"acctid":"u001","rule_info":{"groupid":114,"groupname":"大小周",
              "checkintime":[{"work_sec":32400,"off_work_sec":64800,"rest_times":[]},{"work_sec":68400,"off_work_sec":75600}]}}}]}
            """;
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("checkin/getcheckin_daydata", (_, _) => response);

        var rules = await CreateClient(handler).GetDayRulesAsync(Connection, ["u001"], From, From.AddDays(30));

        var rule = rules.Single();
        rule.UserId.ShouldBe("u001");
        rule.DateUtc.ShouldBe(Utc(1788220800));
        rule.GroupName.ShouldBe("大小周");
        rule.Segments.ShouldBe([new WeComShiftSegment(32400, 64800), new WeComShiftSegment(68400, 75600)]);
    }

    [Fact]
    public async Task Day_reports_read_rule_summary_exceptions_overtime_and_leave_items()
    {
        const string response = """
            {"errcode":0,"datas":[
              {"base_info":{"date":1788220800,"acctid":"u001","day_type":0,"rule_info":{"groupname":"大小周","schedulename":"白班",
                 "checkintime":[{"work_sec":32400,"off_work_sec":64800}]}},
               "summary_info":{"checkin_count":2,"regular_work_sec":30000,"standard_work_sec":28800,"earliest_time":32460,"lastest_time":64900},
               "exception_infos":[{"exception":1,"count":1,"duration":300}],
               "ot_info":{"ot_status":1,"ot_duration":3600},
               "sp_items":[{"type":1,"name":"事假","count":1,"duration":14400,"time_type":1},{"type":1,"name":"病假","count":1,"duration":86400,"time_type":0}]},
              {"base_info":{"date":1788307200,"acctid":"u001","day_type":1},"summary_info":{"earliest_time":0}}]}
            """;
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("checkin/getcheckin_daydata", (_, _) => response);

        var reports = await CreateClient(handler).GetDayReportsAsync(Connection, "u001", From, From.AddDays(2));

        reports.Count.ShouldBe(2);
        var day = reports[0];
        day.Date.ShouldBe(Utc(1788220800));
        day.GroupName.ShouldBe("大小周");
        day.ScheduleName.ShouldBe("白班");
        day.DayType.ShouldBe(0);
        day.Segments.ShouldBe([new WeComShiftSegment(32400, 64800)]);
        day.CheckinCount.ShouldBe(2);
        day.RegularWorkSec.ShouldBe(30000);
        day.StandardWorkSec.ShouldBe(28800);
        day.EarliestTime.ShouldBe(32460);
        day.LatestTime.ShouldBe(64900);
        day.Exceptions.ShouldBe([new WeComDayReportException(1, 1, 300)]);
        day.OvertimeSec.ShouldBe(3600);
        day.SpItems.ShouldBe([new WeComDayReportSpItem(1, "事假", 1, 14400, true), new WeComDayReportSpItem(1, "病假", 1, 86400, false)]);

        var rest = reports[1];
        rest.DayType.ShouldBe(1);
        rest.GroupName.ShouldBe("");
        rest.Segments.ShouldBeEmpty();
        rest.EarliestTime.ShouldBeNull();
        rest.LatestTime.ShouldBeNull();
        rest.Exceptions.ShouldBeEmpty();
        rest.SpItems.ShouldBeEmpty();
        rest.OvertimeSec.ShouldBe(0);
    }

    [Fact]
    public async Task Punch_details_read_location_wifi_device_and_notes()
    {
        const string response = """
            {"errcode":0,"checkindata":[
              {"userid":"u001","groupname":"总部","checkin_type":"上班打卡","exception_type":"地点异常","checkin_time":1788220860,"sch_checkin_time":1788220800,
               "location_title":"科技园","location_detail":"南山区","wifiname":"corp-wifi","deviceid":"dev-1","notes":"外勤"},
              {"userid":"u001","checkin_type":"下班打卡","checkin_time":1788250000,"sch_checkin_time":0}]}
            """;
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("checkin/getcheckindata", (_, _) => response);

        var details = await CreateClient(handler).GetPunchDetailsAsync(Connection, "u001", From, From.AddDays(1));

        details.ShouldBe(
        [
            new WeComPunchDetail("总部", "上班打卡", "地点异常", Utc(1788220860), Utc(1788220800), "科技园", "南山区", "corp-wifi", "dev-1", "外勤"),
            new WeComPunchDetail("", "下班打卡", "", Utc(1788250000), null, "", "", "", "", "")
        ]);
    }

    [Theory]
    [InlineData(60111)]
    [InlineData(301023)]
    public async Task Unknown_or_deleted_account_gives_empty_live_reads(int errcode)
    {
        var body = $$"""{"errcode":{{errcode}},"errmsg":"x"}""";
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token())
            .On("checkin/getcheckin_daydata", (_, _) => body).On("checkin/getcheckindata", (_, _) => body);
        var client = CreateClient(handler);

        (await client.GetDayReportsAsync(Connection, "u001", From, From.AddDays(1))).ShouldBeEmpty();
        (await client.GetPunchDetailsAsync(Connection, "u001", From, From.AddDays(1))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Deleted_member_gives_empty_live_reads_and_rate_limit_is_thrown_without_retry()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("checkin/getcheckin_daydata", (_, n) => n == 1
                ? """{"errcode":301023,"errmsg":"member deleted"}"""
                : """{"errcode":45009,"errmsg":"api freq out of limit"}""")
            .On("checkin/getcheckindata", (_, _) => """{"errcode":301023,"errmsg":"member deleted"}""");
        var client = CreateClient(handler);

        (await client.GetDayReportsAsync(Connection, "u001", From, From.AddDays(1))).ShouldBeEmpty();
        (await client.GetPunchDetailsAsync(Connection, "u001", From, From.AddDays(1))).ShouldBeEmpty();

        var ex = await Should.ThrowAsync<BusinessException>(() => client.GetDayReportsAsync(Connection, "u001", From, From.AddDays(1)));
        ex.Code.ShouldBe(AttendanceErrorCodes.WeComRequestFailed);
        handler.Calls("checkin/getcheckin_daydata").ShouldBe(2);
    }

    [Fact]
    public async Task Checkin_calls_are_rejected_beyond_the_user_and_day_limits()
    {
        var client = CreateClient(new FakeWeComHandler());
        var tooMany = Enumerable.Range(0, 101).Select(i => $"u{i:000}").ToList();

        await Should.ThrowAsync<ArgumentException>(() => client.GetPunchesAsync(Connection, tooMany, From, From.AddDays(1)));
        await Should.ThrowAsync<ArgumentException>(() => client.GetDayRulesAsync(Connection, tooMany, From, From.AddDays(1)));
        await Should.ThrowAsync<ArgumentException>(() => client.GetPunchesAsync(Connection, ["u001"], From, From.AddDays(31)));
        await Should.ThrowAsync<ArgumentException>(() => client.GetDayRulesAsync(Connection, ["u001"], From, From.AddDays(31)));
        await Should.ThrowAsync<ArgumentException>(() => client.ListApprovalNumbersAsync(Connection, From, From.AddDays(32), 1, null));
    }

    [Fact]
    public async Task Request_failures_report_api_and_code_without_secret_or_token()
    {
        var longMessage = new string('x', 200);
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token("tok-sensitive"))
            .On("checkin/getcheckin_daydata", (_, _) => $$"""{"errcode":60011,"errmsg":"{{longMessage}}"}""");

        var ex = await Should.ThrowAsync<BusinessException>(
            () => CreateClient(handler).GetDayRulesAsync(Connection, ["u001"], From, From.AddDays(1)));

        ex.Code.ShouldBe(AttendanceErrorCodes.WeComRequestFailed);
        var detail = ex.Data["Detail"].ShouldBeOfType<string>();
        detail.ShouldStartWith("checkin/getcheckin_daydata 60011");
        detail.ShouldNotContain(Secret);
        detail.ShouldNotContain("tok-sensitive");
        detail.Length.ShouldBeLessThan(120);
    }

    [Fact]
    public async Task Http_failure_on_token_is_reported_without_the_url()
    {
        var handler = new FakeWeComHandler { TokenStatus = HttpStatusCode.BadGateway };

        var ex = await Should.ThrowAsync<BusinessException>(() => CreateClient(handler).GetMembersAsync(Connection));

        var detail = ex.Data["Detail"].ShouldBeOfType<string>();
        detail.ShouldContain("502");
        detail.ShouldNotContain(Secret);
    }

    [Fact]
    public async Task Probe_checks_the_first_member_punches_and_returns_the_member_count()
    {
        var handler = new FakeWeComHandler()
            .On("gettoken", (_, _) => Token())
            .On("user/simplelist", (_, _) => MembersJson)
            .On("checkin/getcheckindata", (_, _) => """{"errcode":0,"checkindata":[]}""");

        var count = await CreateClient(handler).ProbeAsync(Connection);

        count.ShouldBe(2);
        var body = JsonDocument.Parse(handler.Bodies("checkin/getcheckindata").Single()).RootElement;
        body.GetProperty("useridlist").EnumerateArray().Select(e => e.GetString()).ShouldBe(["u001"]);
    }

    [Fact]
    public async Task Message_with_a_complete_card_is_sent_as_textcard()
    {
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("message/send", (_, _) => """{"errcode":0,"errmsg":"ok"}""");

        var result = await CreateClient(handler).SendMessageAsync(Connection,
            new WeComOutgoingMessage("ZhangSan", 1000002, "考勤提醒", "01-06 周二 旷工", "https://hrc.example.com/my?period=2026-01", null));

        result.ShouldBe(new WeComSendResult(0, null, false));
        var body = JsonDocument.Parse(handler.Bodies("message/send").Single()).RootElement;
        body.GetProperty("touser").GetString().ShouldBe("ZhangSan");
        body.GetProperty("agentid").GetInt32().ShouldBe(1000002);
        body.GetProperty("msgtype").GetString().ShouldBe("textcard");
        var card = body.GetProperty("textcard");
        card.GetProperty("title").GetString().ShouldBe("考勤提醒");
        card.GetProperty("description").GetString().ShouldBe("01-06 周二 旷工");
        card.GetProperty("url").GetString().ShouldBe("https://hrc.example.com/my?period=2026-01");
        card.GetProperty("btntxt").GetString().ShouldBe("查看详情");
        body.TryGetProperty("text", out _).ShouldBeFalse();
        body.GetProperty("safe").GetInt32().ShouldBe(0);
        body.GetProperty("enable_id_trans").GetInt32().ShouldBe(0);
        body.GetProperty("enable_duplicate_check").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Message_without_a_link_is_sent_as_text()
    {
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("message/send", (_, _) => """{"errcode":0,"errmsg":"ok"}""");

        await CreateClient(handler).SendMessageAsync(Connection, new WeComOutgoingMessage("u001", 7, "考勤提醒", "正文", null, "考勤提醒\n正文"));

        var body = JsonDocument.Parse(handler.Bodies("message/send").Single()).RootElement;
        body.GetProperty("msgtype").GetString().ShouldBe("text");
        body.GetProperty("text").GetProperty("content").GetString().ShouldBe("考勤提醒\n正文");
        body.TryGetProperty("textcard", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("""{"errcode":0,"errmsg":"ok","invaliduser":"zhangsan"}""", 0, true)]       // 企微返回的账号已转小写
    [InlineData("""{"errcode":0,"errmsg":"ok","invaliduser":"other|zhangsan"}""", 0, true)]
    [InlineData("""{"errcode":0,"errmsg":"ok","invaliduser":"zhangsan2"}""", 0, false)]
    [InlineData("""{"errcode":81013,"errmsg":"user & party & tag all invalid"}""", 81013, true)]
    [InlineData("""{"errcode":60020,"errmsg":"not allow to access from your ip"}""", 60020, false)]
    public async Task Send_errors_are_returned_not_thrown_and_invalid_recipients_are_flagged(string response, int errcode, bool invalid)
    {
        var handler = new FakeWeComHandler().On("gettoken", (_, _) => Token()).On("message/send", (_, _) => response);

        var result = await CreateClient(handler).SendMessageAsync(Connection, new WeComOutgoingMessage("ZhangSan", 1, null, null, null, "hi"));

        result.ErrCode.ShouldBe(errcode);
        result.InvalidUser.ShouldBe(invalid);
    }

    private static DateTime Utc(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    private static string? Json(string body, string name) =>
        JsonDocument.Parse(body).RootElement.GetProperty(name).GetString();

    private static List<(string Key, string Value)> Filters(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("filters").EnumerateArray()
            .Select(f => (f.GetProperty("key").GetString()!, f.GetProperty("value").GetString()!)).ToList();

    private static WeComApiClient CreateClient(FakeWeComHandler handler)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(WeComApiClient.HttpClientName).Returns(_ => new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("https://qyapi.example.test/cgi-bin/")
        });
        return new WeComApiClient(factory)
        {
            CheckinSpacing = TimeSpan.Zero,
            DayReportSpacing = TimeSpan.Zero,
            ApprovalDetailSpacing = TimeSpan.Zero
        };
    }

    /// <summary>按接口路径应答；回调参数是查询串（取 access_token 用）与调用次序（从 1 起）或请求体。</summary>
    private sealed class FakeWeComHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<string, int, string>> _routes = new();
        private readonly Dictionary<string, List<string>> _bodies = new();
        private readonly Dictionary<string, int> _calls = new();

        public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;

        public FakeWeComHandler On(string api, Func<string, int, string> respond)
        {
            _routes[api] = respond;
            return this;
        }

        public int Calls(string api) => _calls.GetValueOrDefault(api);

        public IReadOnlyList<string> Bodies(string api) => _bodies.GetValueOrDefault(api) ?? [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var api = request.RequestUri!.AbsolutePath["/cgi-bin/".Length..];
            if (api == "gettoken" && TokenStatus != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(TokenStatus);
            }

            if (!_routes.TryGetValue(api, out var respond))
            {
                throw new InvalidOperationException($"unexpected call {api}");
            }

            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var count = _calls[api] = _calls.GetValueOrDefault(api) + 1;
            if (!_bodies.TryGetValue(api, out var list))
            {
                _bodies[api] = list = [];
            }

            list.Add(body);

            // POST 接口按请求体应答，GET 接口按查询串应答
            var json = respond(request.Method == HttpMethod.Post ? body : request.RequestUri.Query, count);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
