using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;

using Pinula.Admin.Data;

namespace Pinula.Admin.Services;

public sealed class IngredientPrompts(ComfyUiClient comfyUi, IConfiguration configuration)
    : ImagePrompts("Images:Ingredients", comfyUi, configuration)
{
    private Dictionary<Guid, string>? _looks;

    public override async Task<string> WriteAsync(QueuedItem item, CancellationToken ct)
    {
        _looks ??= await LoadLooksAsync(ct);
        return _looks.TryGetValue(item.Id, out string? look) ? look : await base.WriteAsync(item, ct);
    }

    protected override Task<(string Title, string Text)> DescribeAsync(QueuedItem item)
    {
        var ingredient = (QueuedIngredient)item;
        return Task.FromResult((ingredient.EnglishName, $"""
                                                         Ingredient: {ingredient.EnglishName}
                                                         Czech name: {ingredient.CzechName}
                                                         Shop section: {ingredient.ShoppingCategory}
                                                         """));
    }

    private async Task<Dictionary<Guid, string>> LoadLooksAsync(CancellationToken ct)
    {
        string json = await File.ReadAllTextAsync(GetPath("Images:Ingredients:Looks"), ct);
        return JsonSerializer.Deserialize<Dictionary<Guid, string>>(json)!;
    }
}
