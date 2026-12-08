using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

public class ImportFormatRegistry : ITransientDependency
{
    private readonly IReadOnlyList<IImportFileFormat> _formats;
    private readonly IWeComFileReader _reader;

    public ImportFormatRegistry(IEnumerable<IImportFileFormat> formats, IWeComFileReader reader)
    {
        _formats = formats.ToList();
        _reader = reader;
    }

    /// <summary>某种类各版式的人可读期望，按注册顺序。</summary>
    public virtual IReadOnlyList<string> ExpectationsOf(ImportKind kind) => _formats.Where(f => f.Kind == kind).Select(f => f.Expectation).ToList();

    public virtual IImportFileFormat<TResult> Resolve<TResult>(ImportKind kind, Stream stream) where TResult : ImportParseResultBase
    {
        var candidates = _formats.Where(f => f.Kind == kind).ToList();
        if (candidates.Count == 0) throw new BusinessException(AttendanceErrorCodes.ImportKindUnsupported).WithData("Kind", kind);

        var signature = _reader.ReadSignature(stream);
        var match = candidates.FirstOrDefault(f => f.Matches(signature))
            ?? throw new BusinessException(AttendanceErrorCodes.ImportFileFormatInvalid)
                .WithData("Reason", $"文件不符合 {kind} 的任何已知格式。期望：{string.Join("；", candidates.Select(c => $"{c.Name}（{c.Expectation}）"))}。实际 sheet：{string.Join("、", signature.SheetNames)}");
        return match as IImportFileFormat<TResult>
            ?? throw new BusinessException(AttendanceErrorCodes.ImportKindUnsupported).WithData("Kind", kind).WithData("Format", match.Name);
    }
}
