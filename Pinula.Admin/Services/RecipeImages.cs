using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;

namespace Pinula.Admin.Services;

public sealed class RecipeImages(IConfiguration configuration)
{
    private readonly string _root = AppFolder.GetFile("images");

    public int PerRecipe { get; } = Math.Max(1, configuration.GetValue("Images:PerRecipe", 2));

    public IReadOnlyList<string> GetFiles(Guid recipeId)
    {
        string folder = GetFolder(recipeId);
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.jpg").Order().ToList() : [];
    }

    public bool IsComplete(Guid recipeId) => GetFiles(recipeId).Count >= PerRecipe;

    public async Task SaveAsync(Guid recipeId, byte[] image, CancellationToken ct)
    {
        string path = Path.Combine(Directory.CreateDirectory(GetFolder(recipeId)).FullName, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}.jpg");
        string temporaryPath = path + ".tmp";

        await File.WriteAllBytesAsync(temporaryPath, image, ct);
        File.Move(temporaryPath, path);
    }

    public void Delete(Guid recipeId)
    {
        string folder = GetFolder(recipeId);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    public void DeleteAll()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string GetFolder(Guid recipeId) => Path.Combine(_root, recipeId.ToString());
}
