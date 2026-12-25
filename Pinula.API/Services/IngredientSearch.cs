using System.Text.RegularExpressions;

using Pinula.API.Context;
using Pinula.API.Models;
using Pinula.Shared.Enums;
using Pinula.Shared.Services;

namespace Pinula.API.Services;

public static partial class IngredientSearch
{
    private const int MinStemLength = 3;
    private const int MaxEndingLength = 3;

    public sealed record SearchWord(string Text, string Stem);

    public static List<SearchWord> ParseWords(string? searchTerm, string lang)
    {
        var normalized = (searchTerm ?? string.Empty)
            .RemoveDiacritics()
            .ToLowerInvariant()
            .Replace("yoghurt", "yogurt");

        return normalized
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct()
            .Select(word => new SearchWord(word, GetStem(word, lang)))
            .ToList();
    }

    public static IQueryable<Ingredient> WhereMatches(this IQueryable<Ingredient> query, IEnumerable<SearchWord> words, string lang)
    {
        foreach (var (text, stem) in words)
        {
            query = lang == "cs"
                ? query.Where(i => i.SearchCs!.Contains(stem) || i.SearchEn!.Contains(text))
                : query.Where(i => i.SearchEn!.Contains(stem) || i.SearchCs!.Contains(text));
        }

        return query;
    }

    public static IQueryable<Guid> OrderByRelevance(this IQueryable<Ingredient> query, IReadOnlyList<SearchWord> words, string lang)
    {
        if (words.Count == 0)
        {
            return query
                .OrderBy(i => i.Source == IngredientSource.OpenFoodFacts && i.Type == IngredientType.Base)
                .ThenByDescending(i => i.Popularity)
                .ThenBy(i => i.Id)
                .Select(i => i.Id);
        }

        var phrase = string.Join(' ', words.Select(w => w.Text));
        var texts = words.Select(w => w.Text).ToArray();
        var stems = words.Select(w => w.Stem).ToArray();
        var singleStem = words.Count == 1 ? stems[0] : null;
        var maxNameLength = (singleStem?.Length ?? 0) + MaxEndingLength;

        return query
            .Select(i => new
            {
                i.Id,
                IsFromOff = i.Type == IngredientType.Base && i.Source == IngredientSource.OpenFoodFacts,
                i.Popularity,
                Name = PinulaDbContext.SearchNormalize(PinulaDbContext.Translation(i.Names, lang)) ?? "",
                Brand = PinulaDbContext.SearchNormalize(i.Brand) ?? ""
            })
            .OrderByDescending(x => x.Name == phrase)
            .ThenByDescending(x => singleStem != null && x.Name.StartsWith(singleStem) && x.Name.Length <= maxNameLength && !x.Name.Contains(" "))
            .ThenByDescending(x => texts.Count(t => (" " + x.Name + " " + x.Brand + " ").Contains(" " + t + " ")))
            .ThenByDescending(x => stems.Count(s => (" " + x.Name + " " + x.Brand).Contains(" " + s)))
            .ThenBy(x => x.IsFromOff)
            .ThenByDescending(x => x.Popularity)
            .ThenBy(x => x.Name.Length)
            .ThenBy(x => x.Id)
            .Select(x => x.Id);
    }

    private static string GetStem(string word, string lang)
    {
        var ending = lang == "cs" ? CzechEnding() : EnglishEnding();
        var stem = ending.Replace(word, string.Empty);

        return stem.Length >= MinStemLength ? stem : word;
    }

    [GeneratedRegex("(?<=.{4})[aeiouy]$")]
    private static partial Regex CzechEnding();

    [GeneratedRegex("(?<=.{3})(ies|oes|es|s)$|(?<=.{4})[aeoy]$")]
    private static partial Regex EnglishEnding();
}
