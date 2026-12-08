using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class ImportBatchRow_Tests
{
    [Fact]
    public void Should_Keep_Truncation_Marker_When_Message_Exceeds_Max_Length()
    {
        var prefix = "本批涉及员工中 20 人的企微规则名未匹配到任何在用考勤组，请核对主数据：";
        var accounts = string.Join("、", Enumerable.Range(1, 20).Select(i => $"u{i:D10}.dept.longexternalaccountname"));
        var message = prefix + accounts + " …";   // 前缀 + 20 个长账号，总长会超过 512

        message.Length.ShouldBeGreaterThan(AttendanceConsts.MaxImportMessageLength);   // 断言前置条件本身成立，避免测试因样例数据变化而变得无意义

        var row = new ImportBatchRow(Guid.NewGuid(), null, Guid.NewGuid(), 0, ImportRowOutcome.Warning, null, null, message);

        row.Message.Length.ShouldBeLessThanOrEqualTo(AttendanceConsts.MaxImportMessageLength);
        row.Message.ShouldEndWith("…");
    }
}
