using System.Reflection;
using System.Xml.Linq;
using FluentAssertions;
using Pinula.Shared.Constants;

namespace Pinula.API.Tests.Shared;

public class ApiErrorsResourceTests
{
    [Theory]
    [InlineData("App.resx")]
    [InlineData("App.cs.resx")]
    public void EveryApiErrorCode_ExistsInResx(string fileName)
    {
        var resxKeys = XDocument.Load(Path.Combine(FindRepositoryRoot(), "Pinula.WASM", "Resources", fileName))
            .Root!.Elements("data")
            .Select(e => e.Attribute("name")!.Value)
            .ToHashSet();

        var codes = AllCodes(typeof(ApiErrors)).ToList();

        codes.Should().NotBeEmpty();
        codes.Should().OnlyContain(code => resxKeys.Contains(code), $"every ApiErrors value must be a key in {fileName}");
    }

    private static IEnumerable<string> AllCodes(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .Concat(type.GetNestedTypes().SelectMany(AllCodes));

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "CookRecipesApp.slnx")))
            dir = dir.Parent;
        return dir.FullName;
    }
}
