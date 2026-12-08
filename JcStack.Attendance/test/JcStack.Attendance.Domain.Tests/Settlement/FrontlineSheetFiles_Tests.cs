using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class FrontlineSheetFiles_Tests
{
    private static readonly DateTime T0 = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly October = new(2026, 10, 1);

    private static FrontlineSheetFile File(string name, int hour, Guid? batchId = null)
        => new(name, T0.AddHours(hour), null, batchId ?? Guid.NewGuid(), Array.Empty<FrontlineSheet>());

    [Fact]
    public void A_newer_file_with_the_same_name_replaces_the_older_one_and_other_files_stay()
    {
        var lockOld = File("产品B生产.xlsx", 0);
        var gearbox = File("产品A生产.xlsx", 1);
        var lockNew = File("产品B生产.XLSX", 2);

        var effective = FrontlineSheetFiles.Effective(new[] { lockOld, gearbox, lockNew });

        effective.ShouldBe(new[] { gearbox, lockNew }, ignoreOrder: true);
    }

    [Fact]
    public void Content_uploaded_on_the_reconcile_page_before_imports_is_replaced_per_file_by_an_import_of_the_same_name()
    {
        // 改用导入之前整体上传的一行里有两份文件：只替换同名的那份
        var legacy = new ReconcileSnapshot(Guid.NewGuid(), null, "2026-10", ReconcileSnapshotKind.FrontlineSheets);
        legacy.Replace("仓库考勤.xlsx、一车间考勤.xlsx", FrontlineSnapshot.Serialize(new[]
        {
            new FrontlineUpload("仓库考勤.xlsx", Sheet("10月")), new FrontlineUpload("一车间考勤.xlsx", Sheet("10月"))
        }), T0, null);
        var imported = File("一车间考勤.xlsx", 1);

        var effective = FrontlineSheetFiles.Effective(FrontlineSheetFiles.Of(legacy).Append(imported));

        effective.Select(f => (f.FileName, f.ImportBatchId)).ShouldBe(new (string, Guid?)[] { ("仓库考勤.xlsx", null), ("一车间考勤.xlsx", imported.ImportBatchId) }, ignoreOrder: true);
    }

    [Theory]
    [InlineData("2026-10-01", 1, null, true)]
    [InlineData("2026-09-01", 1, null, false)]
    [InlineData(null, 1, "认不出月份", false)]
    [InlineData("2026-10-01", 0, null, false)]
    public void Only_a_readable_sheet_of_the_chosen_month_with_people_is_used(string? month, int people, string? problem, bool used)
    {
        var sheet = new FrontlineSheet("表", "", month == null ? null : DateOnly.Parse(month), problem,
            Enumerable.Range(0, people).Select(i => Person($"p{i}")).ToList());

        (FrontlineSheetFiles.SkipReason(sheet, October) == null).ShouldBe(used);
    }

    /// <param name="sheets">逗号分隔的表：「月份」或「月份:人数」，月份写 ? 表示认不出月份。</param>
    /// <param name="failure">* 表示有失败原因、内容不限。</param>
    [Theory]
    [InlineData("2026-11-01", "2026-11-01", "2026-11-01", null)]
    [InlineData("2026-11-01", "2026-10-01", "2026-11-01", null)]
    [InlineData(null, "2026-10-01,2026-10-01", "2026-10-01", null)]
    [InlineData(null, "?,2026-10-01,2026-11-01:0", "2026-10-01", null)]
    [InlineData(null, "2026-10-01,2026-11-01", null, "一个文件里有几个月的表，请分开导入")]
    [InlineData(null, "?,2026-11-01:0", null, "*")]
    public void The_month_of_a_clerk_sheet_file_is_the_locked_month_or_the_one_month_its_usable_sheets_are_for(
        string? locked, string sheets, string? month, string? failure)
    {
        var parsed = sheets.Split(',').Select((spec, i) =>
        {
            var parts = spec.Split(':');
            var people = parts.Length > 1 ? int.Parse(parts[1]) : 1;
            return new FrontlineSheet($"表{i}", "", parts[0] == "?" ? null : DateOnly.Parse(parts[0]), null,
                Enumerable.Range(0, people).Select(n => Person($"p{n}")).ToList());
        }).ToList();

        var chosen = FrontlineSheetFiles.ChooseMonth(parsed, locked == null ? null : DateOnly.Parse(locked));

        chosen.Month.ShouldBe(month == null ? (DateOnly?)null : DateOnly.Parse(month));
        if (failure == null) chosen.Failure.ShouldBeNull();
        else if (failure == "*") chosen.Failure.ShouldNotBeNullOrWhiteSpace();
        else chosen.Failure.ShouldBe(failure);
    }

    [Fact]
    public void A_person_in_two_differently_named_files_is_taken_from_the_newer_file_only()
    {
        var older = new FrontlineSheetFile("产品A质量部10.xlsx", T0, null, Guid.NewGuid(), new[] { Sheet("10月IQC", "张 三", "李四") });
        var newer = new FrontlineSheetFile("产品A质量部考勤10月.xlsx", T0.AddHours(1), null, Guid.NewGuid(), new[] { Sheet("10月IQC", "张三"), Sheet("10月IPQC", "王五") });

        var used = FrontlineSheetFiles.UsedPeople(new[] { older, newer }, October);

        used.Select(x => (x.File.FileName, x.Person.Name.Replace(" ", ""))).OrderBy(x => x.Item2, StringComparer.Ordinal).ShouldBe(new[]
        {
            ("产品A质量部考勤10月.xlsx", "张三"), ("产品A质量部10.xlsx", "李四"), ("产品A质量部考勤10月.xlsx", "王五")
        });
    }

    [Fact]
    public void The_same_person_on_two_sheets_of_one_file_counts_on_both()
    {
        var file = new FrontlineSheetFile("a.xlsx", T0, null, Guid.NewGuid(), new[] { Sheet("上", "张三"), Sheet("下", "张三") });

        FrontlineSheetFiles.UsedPeople(new[] { file }, October).Count.ShouldBe(2);
    }

    [Fact]
    public void A_person_whose_two_files_each_hold_days_the_other_lacks_is_kept_from_both()
    {
        // 月中调部门：两个部门的表各记半个月，都要比
        var firstHalf = new FrontlineSheetFile("一车间.xlsx", T0, null, Guid.NewGuid(), new[] { SheetOf("10月", PersonOn("张三", 1, 15)) });
        var secondHalf = new FrontlineSheetFile("仓库.xlsx", T0.AddHours(1), null, Guid.NewGuid(), new[] { SheetOf("10月", PersonOn("张三", 16, 31)) });

        var (used, superseded) = FrontlineSheetFiles.Resolve(new[] { firstHalf, secondHalf }, October);

        used.Select(x => x.File.FileName).ShouldBe(new[] { "仓库.xlsx", "一车间.xlsx" }, ignoreOrder: true);
        superseded.ShouldBeEmpty();
    }

    [Fact]
    public void An_older_draft_row_is_reported_as_superseded_by_the_newer_file()
    {
        var draft = new FrontlineSheetFile("旧稿.xlsx", T0, null, Guid.NewGuid(), new[] { SheetOf("10月", PersonOn("张三", 1, 20)) });
        var final = new FrontlineSheetFile("新稿.xlsx", T0.AddHours(1), null, Guid.NewGuid(), new[] { SheetOf("10月", PersonOn("张三", 1, 31)) });

        var (used, superseded) = FrontlineSheetFiles.Resolve(new[] { draft, final }, October);

        used.Single().File.FileName.ShouldBe("新稿.xlsx");
        superseded.Single().ShouldBe(new FrontlineSuperseded("旧稿.xlsx", "10月", "张三", "新稿.xlsx"));
    }

    private static FrontlineSheet SheetOf(string name, params FrontlinePerson[] people) => new(name, "", October, null, people);

    private static FrontlinePerson PersonOn(string name, int fromDay, int toDay)
        => new(name, Enumerable.Range(fromDay, toDay - fromDay + 1).ToDictionary(d => new DateOnly(2026, 10, d), _ => new FrontlineCell("8", 8m, ClerkMarks.None)),
            new Dictionary<string, (string, decimal?)>(), new Dictionary<DateOnly, decimal>());

    private static FrontlineSheet Sheet(string name, params string[] people) => new(name, "", October, null, people.Select(Person).ToList());

    private static FrontlineSheet Sheet(string name) => new(name, "", October, null, new[] { Person("a") });

    private static FrontlinePerson Person(string name)
        => new(name, new Dictionary<DateOnly, FrontlineCell>(), new Dictionary<string, (string, decimal?)>(), new Dictionary<DateOnly, decimal>());
}
