using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Import.Parsing;

namespace JcStack.Attendance.Import;

public sealed record RosterSpan(DateOnly HireDate, DateOnly? LeaveDate);

/// <param name="ProfileRow">写主档、部门、考勤组用的那一行：入职日期最晚的一行（同日取行号大的）。</param>
/// <param name="MergedRowNos">因区间重叠被合并的行号（录重），为空表示没有合并。</param>
public sealed record RosterPerson(string Name, IReadOnlyList<HrRosterRow> Rows, HrRosterRow ProfileRow, IReadOnlyList<RosterSpan> Spans, IReadOnlyList<int> MergedRowNos);

public sealed record RosterPersonGrouping(IReadOnlyList<RosterPerson> Persons, IReadOnlyList<(string Name, IReadOnlyList<int> RowNos)> OpenRowsSharingName);

/// <summary>系统里姓名唯一，花名册里同一姓名的多行就是同一个人的多条记录：区间重叠是 HR 录重，合并成一段；不重叠是多段任职。
/// 两行以上都没有离职日期分不清是录重还是两个同名的人，单独报出，由调用方拒绝整份文件。</summary>
public static class HrRosterPersons
{
    public static RosterPersonGrouping Group(IReadOnlyList<HrRosterRow> rows)
    {
        var persons = new List<RosterPerson>();
        var open = new List<(string, IReadOnlyList<int>)>();
        foreach (var byName in rows.GroupBy(r => r.Name, StringComparer.Ordinal))
        {
            var list = byName.OrderBy(r => r.HireDate).ThenBy(r => r.RowNo).ToList();
            var openRows = list.Where(r => r.LeaveDate == null).Select(r => r.RowNo).ToList();
            if (openRows.Count > 1) { open.Add((byName.Key, openRows)); continue; }

            var spans = new List<RosterSpan>();
            var merged = new List<int>();
            var cluster = new List<HrRosterRow>();
            DateOnly clusterEnd = default;
            foreach (var row in list)
            {
                if (cluster.Count > 0 && row.HireDate > clusterEnd) { Close(cluster, spans, merged); cluster.Clear(); }
                cluster.Add(row);
                var end = row.LeaveDate ?? DateOnly.MaxValue;
                clusterEnd = cluster.Count == 1 || end > clusterEnd ? end : clusterEnd;
            }
            Close(cluster, spans, merged);

            var profile = list.OrderBy(r => r.HireDate).ThenBy(r => r.RowNo).Last();
            persons.Add(new RosterPerson(byName.Key, list, profile, spans, merged.OrderBy(n => n).ToList()));
        }
        return new RosterPersonGrouping(persons, open);
    }

    /// <summary>一组互相重叠的行合成一段：有离职日期的行里取最晚的离职日期，入职日期取那一行的；全组都没有离职日期时只可能是单独一行。</summary>
    private static void Close(List<HrRosterRow> cluster, List<RosterSpan> spans, List<int> merged)
    {
        var closed = cluster.Where(r => r.LeaveDate != null).OrderBy(r => r.LeaveDate).ThenBy(r => r.RowNo).LastOrDefault();
        var basis = closed ?? cluster[0];
        spans.Add(new RosterSpan(basis.HireDate, basis.LeaveDate));
        if (cluster.Count > 1) merged.AddRange(cluster.Select(r => r.RowNo));
    }
}
