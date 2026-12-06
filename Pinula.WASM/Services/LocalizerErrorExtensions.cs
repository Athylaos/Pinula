using Microsoft.Extensions.Localization;

using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.WASM;

public static class LocalizerErrorExtensions
{
    public static string Error(this IStringLocalizer localizer, ApiError? error)
    {
        var code = error?.Code ?? ApiErrors.Unknown;
        var category = code.Contains('.') ? code[..code.LastIndexOf('.')] : code;

        var text = Find(localizer, code) ?? Find(localizer, category) ?? localizer[ApiErrors.Unknown];

        return error?.Args is { Length: > 0 } args ? string.Format(text, args) : text;
    }

    private static string? Find(IStringLocalizer localizer, string key)
    {
        var localized = localizer[key];
        return localized.ResourceNotFound ? null : localized.Value;
    }
}
