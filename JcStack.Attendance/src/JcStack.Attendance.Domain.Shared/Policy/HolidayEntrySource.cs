namespace JcStack.Attendance.Policy;

/// <summary>一条节假日条目是怎么来的。有了它才谈得上「覆盖人工调整」这个选择——
/// 否则系统分不出哪条是预填补的、哪条是人按公司口径改过的。</summary>
public enum HolidayEntrySource
{
    /// <summary>人工录入或调整过。预填默认不动它。</summary>
    Manual = 0,
    /// <summary>由法定放假安排预填而来。源变了就该跟着变。</summary>
    Statutory = 1
}
