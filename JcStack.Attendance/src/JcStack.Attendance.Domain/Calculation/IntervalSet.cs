using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Calculation;

/// <summary>规范化的区间并集：无空区间、按开始排序、互不相交且不相邻。</summary>
public sealed class IntervalSet : IReadOnlyList<UtcInterval>, IEquatable<IntervalSet>
{
    public static readonly IntervalSet Empty = new(Array.Empty<UtcInterval>());
    private readonly UtcInterval[] _items;
    private IntervalSet(UtcInterval[] items) => _items = items;

    public static IntervalSet Of(params UtcInterval[] intervals) => From(intervals);

    public static IntervalSet From(IEnumerable<UtcInterval> intervals)
    {
        var list = new List<UtcInterval>();
        foreach (var iv in intervals.Where(i => !i.IsEmpty).OrderBy(i => i.Start))
        {
            if (list.Count > 0 && iv.Start <= list[^1].End)
            {
                var last = list[^1];
                list[^1] = new UtcInterval(last.Start, iv.End > last.End ? iv.End : last.End);
            }
            else list.Add(iv);
        }
        return list.Count == 0 ? Empty : new IntervalSet(list.ToArray());
    }

    public int Count => _items.Length;
    public UtcInterval this[int index] => _items[index];
    public bool IsEmpty => _items.Length == 0;
    public int TotalMinutes => _items.Sum(i => i.Minutes);
    public bool Contains(DateTime t) => _items.Any(i => i.Contains(t));

    public IntervalSet Union(IntervalSet o) => From(_items.Concat(o._items));
    public IntervalSet Intersect(UtcInterval o) => From(_items.Select(i => i.Intersect(o)));
    public IntervalSet Intersect(IntervalSet o) => From(_items.SelectMany(a => o._items.Select(b => a.Intersect(b))));

    public IntervalSet Subtract(IntervalSet o)
    {
        var result = new List<UtcInterval>();
        foreach (var a in _items)
        {
            var cursor = a.Start;
            foreach (var b in o._items.Where(b => b.End > a.Start && b.Start < a.End))
            {
                if (b.Start > cursor) result.Add(new UtcInterval(cursor, b.Start));
                if (b.End > cursor) cursor = b.End;
            }
            if (cursor < a.End) result.Add(new UtcInterval(cursor, a.End));
        }
        return From(result);
    }

    /// <summary>t 落在某区间内时返回该区间结束，否则返回 t。</summary>
    public DateTime SkipForwardFrom(DateTime t)
    {
        foreach (var i in _items) if (i.Start <= t && t < i.End) return i.End;
        return t;
    }

    /// <summary>t 落在某区间 (Start, End] 内时返回该区间开始，否则返回 t。</summary>
    public DateTime SkipBackwardFrom(DateTime t)
    {
        foreach (var i in _items) if (i.Start < t && t <= i.End) return i.Start;
        return t;
    }

    public bool Equals(IntervalSet? other) => other != null && _items.SequenceEqual(other._items);
    public override bool Equals(object? obj) => Equals(obj as IntervalSet);
    public override int GetHashCode() => _items.Aggregate(0, (h, i) => HashCode.Combine(h, i));
    public IEnumerator<UtcInterval> GetEnumerator() => ((IEnumerable<UtcInterval>)_items).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
