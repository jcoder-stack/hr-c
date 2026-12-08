using Shouldly;
using Xunit;

namespace JcStack.Attendance.EntityFrameworkCore;

public class SortingNormalizer_Tests
{
    private static readonly string[] AllowedFields = { "Code", "Name" };

    [Theory]
    [InlineData(null, "Code")]
    [InlineData("Code desc", "Code desc")]
    [InlineData("code", "Code")]
    [InlineData("Segments.Count desc", "Code")]
    [InlineData("Code asc", "Code")]
    public void Normalizes_To_A_Whitelisted_Field_Or_Falls_Back_To_The_Default(string? sorting, string expected)
        => SortingNormalizer.Normalize(sorting, AllowedFields, "Code").ShouldBe(expected);
}
