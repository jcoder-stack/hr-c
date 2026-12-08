using System;
using System.Collections.Generic;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class ApprovalTextBuilderTests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("utc8", TimeSpan.FromHours(8), "utc8", "utc8");
    private static readonly Dictionary<string, string> Names = new() { ["u001"] = "测试甲", ["u002"] = "测试乙" };

    private static string NameOf(string id) => Names.TryGetValue(id, out var n) ? n : id;

    private static DateTime Utc(string local) => DateTime.SpecifyKind(DateTime.Parse(local).AddHours(-8), DateTimeKind.Utc);

    private static WeComApprovalControl Control(string id, string? text) => new(id, "Text", null, text);

    private static WeComApprovalAction Act(string user, int status, string at, string? speech = null) => new(user, status, speech, Utc(at));

    private static WeComApproval Approval(int status, WeComApprovalExtras extras)
        => new("SP1", status, "u001", Utc("2026-10-01 09:00"), null, null, null, null, extras);

    private static WeComApprovalExtras Flow(IReadOnlyList<WeComApprovalAction> actions, params string[] notifyees)
        => new([], actions, notifyees, []);

    [Theory]
    [InlineData("a", "事假原因", new[] { "a" })]
    [InlineData("a", "事假原因", new[] { "x", "a" })]
    [InlineData("b", "家中有事、探亲", new[] { "a", "b" })]
    public void Field_value_takes_the_first_configured_control_that_has_a_value(string firstWithValue, string expected, string[] ids)
    {
        var controls = new[]
        {
            Control("a", firstWithValue == "a" ? "事假原因" : ""),
            Control("b", "家中有事、探亲")
        };
        ApprovalTextBuilder.FieldValue(controls, ids).ShouldBe(expected);
    }

    [Fact]
    public void Field_value_is_null_when_nothing_is_configured_or_filled()
    {
        var controls = new[] { Control("a", null), Control("b", " ") };
        ApprovalTextBuilder.FieldValue(controls, []).ShouldBeNull();
        ApprovalTextBuilder.FieldValue(controls, ["a", "b", "missing"]).ShouldBeNull();
    }

    [Fact]
    public void Approved_flow_lists_actions_then_cc_lines_stamped_with_the_last_action_time()
    {
        var extras = Flow([Act("u002", 2, "2026-10-01 10:30", "同意"), Act("u001", 2, "2026-10-02 08:05")], "u009");
        ApprovalTextBuilder.ApprovalComment(Approval(2, extras), NameOf, Tz).ShouldBe(
            "已同意|测试乙同意 已同意  10/1 10:30\n已同意|测试甲 已同意  10/2 08:05\n已抄送|u009 已抄送  10/2 08:05");
    }

    [Theory]
    [InlineData(4, "已转审")]
    [InlineData(11, "已退回")]
    [InlineData(3, "已驳回")]
    [InlineData(7, "已处理")]
    public void Action_word_follows_the_wecom_status_code(int actionStatus, string word)
    {
        var extras = Flow([Act("u002", actionStatus, "2026-10-01 10:30")]);
        ApprovalTextBuilder.ApprovalComment(Approval(1, extras), NameOf, Tz).ShouldBe($"{word}|测试乙 {word}  10/1 10:30");
    }

    [Fact]
    public void Same_person_approving_again_at_the_same_instant_without_speech_is_an_auto_approval()
    {
        var extras = Flow([Act("u002", 2, "2026-10-01 10:30"), Act("u002", 2, "2026-10-01 10:30"), Act("u002", 2, "2026-10-01 10:30", "好")]);
        ApprovalTextBuilder.ApprovalComment(Approval(1, extras), NameOf, Tz).ShouldBe(
            "已同意|测试乙 已同意  10/1 10:30\n已同意|测试乙 已自动同意  10/1 10:30\n已同意|测试乙好 已同意  10/1 10:30");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(1)]
    public void Cc_lines_only_follow_approved_or_revoked_after_approval(int approvalStatus)
    {
        var extras = Flow([Act("u002", 2, "2026-10-01 10:30")], "u009");
        ApprovalTextBuilder.ApprovalComment(Approval(approvalStatus, extras), NameOf, Tz).ShouldNotContain("已抄送");
    }

    [Fact]
    public void Cc_time_is_the_latest_action_even_when_the_flow_is_not_in_time_order()
    {
        // 企微的审批记录按节点排列，不保证按时间先后；抄送发生在最后一次处理之后
        var extras = Flow([Act("u002", 2, "2026-10-02 09:00"), Act("u003", 2, "2026-10-01 10:30")], "u009");
        ApprovalTextBuilder.ApprovalComment(Approval(2, extras), NameOf, Tz).ShouldEndWith("\n已抄送|u009 已抄送  10/2 09:00");
    }

    [Fact]
    public void Revoked_after_approval_keeps_the_cc_lines()
    {
        var extras = Flow([Act("u002", 2, "2026-10-01 10:30")], "u009");
        ApprovalTextBuilder.ApprovalComment(Approval(6, extras), NameOf, Tz).ShouldEndWith("\n已抄送|u009 已抄送  10/1 10:30");
    }

    [Fact]
    public void Approval_comment_is_null_without_actions_even_if_there_are_cc_recipients()
    {
        ApprovalTextBuilder.ApprovalComment(Approval(2, Flow([], "u009")), NameOf, Tz).ShouldBeNull();
        ApprovalTextBuilder.ApprovalComment(Approval(2, null!), NameOf, Tz).ShouldBeNull();
    }

    [Theory]
    [InlineData(2, "同意", "测试甲(2026/10/1 09:05:07):[2个附件] 同意")]
    [InlineData(2, "", "测试甲(2026/10/1 09:05:07):[2个附件]")]
    [InlineData(0, "同意", "测试甲(2026/10/1 09:05:07): 同意")]
    [InlineData(0, null, "测试甲(2026/10/1 09:05:07):")]
    public void Remark_puts_attachments_before_the_content(int attachments, string? content, string expected)
    {
        var extras = new WeComApprovalExtras([], [], [], [new WeComApprovalComment("u001", Utc("2026-10-01 09:05:07"), content, attachments)]);
        ApprovalTextBuilder.Remark(Approval(2, extras), NameOf, Tz).ShouldBe(expected);
    }

    [Fact]
    public void Remark_lists_one_comment_per_line_and_is_null_without_comments()
    {
        var extras = new WeComApprovalExtras([], [], [], [
            new WeComApprovalComment("u001", Utc("2026-10-01 09:05:07"), "甲", 0),
            new WeComApprovalComment("u777", Utc("2026-10-11 19:05:07"), "乙", 0)]);
        ApprovalTextBuilder.Remark(Approval(2, extras), NameOf, Tz).ShouldBe("测试甲(2026/10/1 09:05:07): 甲\nu777(2026/10/11 19:05:07): 乙");
        ApprovalTextBuilder.Remark(Approval(2, WeComApprovalExtras.Empty), NameOf, Tz).ShouldBeNull();
    }
}
