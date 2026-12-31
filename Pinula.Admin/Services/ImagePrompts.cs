using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;

using Pinula.Admin.Data;

namespace Pinula.Admin.Services;

public abstract class ImagePrompts(string section, ComfyUiClient comfyUi, IConfiguration configuration)
{
    private const string PhotoMarker = "PHOTO:";
    private const string DescriptionPlaceholder = "{description}";

    protected abstract Task<(string Title, string Text)> DescribeAsync(QueuedItem item);

    public virtual async Task<string> WriteAsync(QueuedItem item, CancellationToken ct)
    {
        (string title, string description) = await DescribeAsync(item);
        string instructions = await File.ReadAllTextAsync(GetPath($"{section}:PromptInstructions"), ct);

        string text = ReplaceFoodWords(title, description, await LoadFoodWordsAsync(ct));
        string answer = await comfyUi.WriteTextAsync(instructions, text, ct);
        int start = answer.LastIndexOf(PhotoMarker, StringComparison.Ordinal);
        string prompt = start < 0 ? "" : answer[(start + PhotoMarker.Length)..].Trim().Trim('*').Trim();
        if (prompt.Length == 0)
            throw new ComfyUiException($"The text model did not return the {PhotoMarker} part.");

        return prompt;
    }

    public string AddStyle(string description)
    {
        string style = configuration[$"{section}:Style"] ?? "";
        return style.Contains(DescriptionPlaceholder)
            ? style.Replace(DescriptionPlaceholder, description)
            : throw new ComfyUiException($"{section}:Style in appsettings.json must contain {DescriptionPlaceholder}.");
    }

    protected string GetPath(string setting) => Path.Combine(AppContext.BaseDirectory,
        configuration[setting] ?? throw new ComfyUiException($"{setting} is missing in appsettings.json."));

    private async Task<FoodWord[]> LoadFoodWordsAsync(CancellationToken ct)
    {
        string json = await File.ReadAllTextAsync(GetPath("Images:FoodWords"), ct);
        return JsonSerializer.Deserialize<FoodWord[]>(json, JsonSerializerOptions.Web)!;
    }

    private static string ReplaceFoodWords(string title, string text, FoodWord[] words)
    {
        // the last entry in food-words.json must stay the general one
        FoodWord[] specific = words[..^1];
        string? generalLook = FindLook(title, specific) ?? FindLook(text, words);
        if (generalLook is null) return text;

        foreach (FoodWord word in specific)
            text = Regex.Replace(text, word.WholeWord, word.Look, RegexOptions.IgnoreCase);

        return Regex.Replace(text, words[^1].WholeWord, _ => generalLook, RegexOptions.IgnoreCase);
    }

    private static string? FindLook(string text, FoodWord[] words) => words
        .Select(word => (word.Look, Match: Regex.Match(text, word.WholeWord, RegexOptions.IgnoreCase)))
        .Where(found => found.Match.Success)
        .Select(found => found.Match.Result(found.Look))
        .FirstOrDefault();

    private sealed record FoodWord(string Pattern, string Look)
    {
        public string WholeWord => $@"\b(?:{Pattern})\b";
    }
}
