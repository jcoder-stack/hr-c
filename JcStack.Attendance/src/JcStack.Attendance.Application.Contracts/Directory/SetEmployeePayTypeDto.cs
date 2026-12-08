using System;
using System.ComponentModel.DataAnnotations;

namespace JcStack.Attendance.Directory;

/// <summary>人工调整计薪方式；PayType 为 null 即未标记。</summary>
[Serializable]
public class SetEmployeePayTypeDto
{
    [EnumDataType(typeof(PayType))]
    public PayType? PayType { get; set; }
}
