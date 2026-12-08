using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class ApprovalControlCatalogTests
{
    private static WeComApproval Approval(string spNo, params WeComApprovalControl[] controls)
        => new(spNo, 2, "u001", new DateTime(2026, 10, 1, 1, 0, 0, DateTimeKind.Utc), null, null, null, null,
            new WeComApprovalExtras(controls, [], [], []));

    [Fact]
    public void Merge_dedupes_by_id_counts_approvals_and_sorts_by_count_then_title()
    {
        var newestFirst = new[]
        {
            Approval("SP3", new("item-1", "Text", "外出事由", "拜访"), new("item-1", "Text", "外出事由", "重复"), new("Selector-2", "Selector", "类别", "公事"),
                new("Text-4", "Text", "备注说明", "z")),
            Approval("SP2", new("item-1", "Textarea", "事由（旧）", "x"), new("Text-3", "Text", "地点", "客户处")),
            Approval("SP1", new("item-1", "Text", "事由（旧）", "y"), new("Text-3", "Text", "地点（旧）", null))
        };

        var merged = ApprovalControlCatalog.Merge(newestFirst);

        merged.Select(c => (c.Id, c.Title, c.Type, c.Count)).ShouldBe(new (string, string?, string, int)[]
        {
            ("item-1", "外出事由", "Text", 3),
            ("Text-3", "地点", "Text", 2),
            ("Text-4", "备注说明", "Text", 1),
            ("Selector-2", "类别", "Selector", 1)
        });
    }
}
