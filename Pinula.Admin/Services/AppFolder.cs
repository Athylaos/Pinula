using System;
using System.IO;

namespace Pinula.Admin.Services;

public static class AppFolder
{
    public static string GetFile(string name)
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "Pinula.Admin");

        Directory.CreateDirectory(folder);
        return Path.Combine(folder, name);
    }
}
