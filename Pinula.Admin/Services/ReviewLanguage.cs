using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

using Microsoft.Extensions.Configuration;

using Pinula.Shared.Interface;

namespace Pinula.Admin.Services;

public sealed partial class ReviewLanguage : ObservableObject
{
    private const string StorageKey = "review_language";

    private readonly ILocalStorage _storage;
    private bool _loaded;

    public IReadOnlyList<CultureInfo> Available { get; }

    [ObservableProperty]
    public partial CultureInfo Current { get; set; }

    public ReviewLanguage(ILocalStorage storage, IConfiguration configuration)
    {
        _storage = storage;
        Available = configuration.GetSection("Review:Languages").GetChildren()
            .Select(language => CultureInfo.GetCultureInfo(language.Value!))
            .ToList();

        if (Available.Count == 0)
            throw new InvalidOperationException("Review:Languages is missing in appsettings.json.");

        Current = Available[0];
    }

    public async Task LoadAsync()
    {
        string? saved = await _storage.GetStringAsync(StorageKey);
        Current = Available.FirstOrDefault(language => language.Name == saved) ?? Current;
        _loaded = true;
    }

    partial void OnCurrentChanged(CultureInfo value)
    {
        // the default from the constructor must not overwrite the saved choice
        if (_loaded)
            _ = _storage.SetStringAsync(StorageKey, value.Name);
    }
}
