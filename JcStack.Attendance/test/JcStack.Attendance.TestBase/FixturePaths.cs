using System;
using System.IO;

namespace JcStack.Attendance;

public static class FixturePaths
{
    public static string WeCom(string fileName) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "WeCom", fileName);
}
