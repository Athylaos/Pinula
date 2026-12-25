using System.Globalization;
using System.Text;

namespace Pinula.Shared.Services;

public static class SearchText
{
    public static string RemoveDiacritics(this string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var result = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) result.Append(c);
        }

        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    public static bool Matches(string query, params IEnumerable<string?> texts)
    {
        var searched = Normalize(string.Join(' ', texts));
        return Normalize(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(searched.Contains);
    }

    private static string Normalize(string text)
    {
        var characters = text.RemoveDiacritics().ToLowerInvariant()
            .Where(c => c is not ('\'' or '’'))
            .Select(c => char.IsLetterOrDigit(c) ? c : ' ');

        return string.Concat(characters);
    }
}
