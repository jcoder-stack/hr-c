using System;

namespace JcStack.Attendance.Policy;

/// <summary>有效时长口径：先按步长与方向取整，再与起步值取大；原始时长为 0 不起步。
/// <paramref name="HalfDayUnit"/> 为真时按天计量（企微「按天」的假别），分钟起步与取整不生效，起步看 <paramref name="MinimumHalfDays"/>：
/// 0 不起步、1 至少半天（碰到的半天按那个半天的实际班内时长整段计）、2 至少一天。半天按当天时间轴切（见 <see cref="Calculation.RequestDurations"/>），
/// 这里只管没有班段的自由打卡班。<paramref name="CountOutsideShift"/> 为真时落在一天内的请假在班外的部分照单据计入（见 <see cref="Calculation.RequestDurations"/>）。</summary>
public sealed record DurationPolicy(int MinimumMinutes, int RoundingMinutes, RoundingMode RoundingMode, bool DeductLunch, bool HalfDayUnit = false, int MinimumHalfDays = 0, bool CountOutsideShift = false)
{
    /// <summary>没有配置口径：原样计入，不取整、不起步、不扣午休。取整、起步与扣减都是业务参数，系统不替业务方选。</summary>
    public static readonly DurationPolicy None = new(0, 1, RoundingMode.Up, false);

    /// <summary>起步按「每次申请」：跨天的申请按天切开后每天按实际计，不起步。按天计量的假每天仍按半天计。</summary>
    public DurationPolicy WithoutMinimum => this with { MinimumMinutes = 0 };

    /// <summary>不取整：相连请假整串只取整一次，零头记在最早那张上，其余各张按实际。</summary>
    public DurationPolicy WithoutRounding => this with { RoundingMinutes = 1 };

    /// <param name="overlappedMinutes">这张申请本身在班内、但被别的申请占掉的分钟。起步看申请本身，占掉的分钟从起步里扣。</param>
    /// <param name="dayMinutes">自由打卡班的当天工时，按天计量时半天取它的一半；有班段的班次传 0，半天由时间轴定，这里原样返回。</param>
    public int Apply(int rawMinutes, int overlappedMinutes = 0, int dayMinutes = 0)
    {
        if (rawMinutes <= 0) return 0;
        if (HalfDayUnit)
        {
            if (dayMinutes <= 0 || MinimumHalfDays <= 0) return rawMinutes;
            var target = MinimumHalfDays >= 2 ? dayMinutes : HalfDays(rawMinutes + overlappedMinutes, dayMinutes);
            return Math.Max(rawMinutes, target - overlappedMinutes);
        }
        var step = Math.Max(1, RoundingMinutes);
        var rounded = RoundingMode switch
        {
            RoundingMode.Up => (int)Math.Ceiling(rawMinutes / (double)step) * step,
            RoundingMode.Down => rawMinutes / step * step,
            _ => (rawMinutes + step / 2) / step * step
        };
        return Math.Max(rounded, MinimumMinutes - overlappedMinutes);
    }

    /// <summary>只取整、不抬高的时长：起步与按天计量抬出来的分钟受当天空余时间限制，取整不受。</summary>
    public int Rounded(int rawMinutes) => HalfDayUnit ? rawMinutes : WithoutMinimum.Apply(rawMinutes);

    // 半天按当天工时的一半；超过半天就是一整天，一天最多按当天工时计
    private static int HalfDays(int minutes, int dayMinutes) => minutes <= dayMinutes / 2 ? dayMinutes / 2 : dayMinutes;
}
