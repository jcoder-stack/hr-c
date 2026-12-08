using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace JcStack.Attendance.Punch;

/// <summary>导出原文的 JSON 列格式；中文不转义，否则一个字占六个字节。</summary>
internal static class WeComRawCellsJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Serialize(IReadOnlyList<WeComRawCell> cells) => JsonSerializer.Serialize(cells, Options);

    public static IReadOnlyList<WeComRawCell> Deserialize(string json) => JsonSerializer.Deserialize<List<WeComRawCell>>(json, Options)!;
}
