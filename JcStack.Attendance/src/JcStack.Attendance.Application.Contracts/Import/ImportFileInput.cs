using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Content;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Import;

[Serializable]
public class ImportFileInput : ExtensibleObject
{
    [Required]
    public ImportKind? Kind { get; set; }
    public bool DryRun { get; set; }
    [Required]
    public IRemoteStreamContent File { get; set; } = null!;
    /// <summary>HR 花名册所属月份、一线文员表用来比对的月份（取该月任一天）；其他种类忽略。</summary>
    public DateOnly? Month { get; set; }
}
