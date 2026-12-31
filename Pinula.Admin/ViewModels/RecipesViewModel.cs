using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Pinula.Admin.Data;
using Pinula.Admin.Services;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.ViewModels;

public class RecipesViewModel(
    RecipeQueue queue,
    IRecipeApiClient api,
    ReviewLanguage language,
    LocalPhotos images,
    ImageGenerator generator) : ReviewViewModel(queue, language, images, generator)
{
    private (Guid Id, CultureInfo Language)? _loadedDetails;

    protected override IOrderedEnumerable<QueuedItem> Sort(IOrderedEnumerable<QueuedItem> items) =>
        items.ThenBy(item => ((QueuedRecipe)item).CookingTime);

    protected override Task<GeneralResponse> SavePhotoAsync(Guid id, Stream photo, string photoName) =>
        api.AdminPublishRecipeAsync(id, photo, photoName, "image/jpeg");

    protected override async Task LoadDetailsAsync()
    {
        if (Current is null)
        {
            Details = null;
            _loadedDetails = null;
            return;
        }

        (Guid Id, CultureInfo Language) requested = (Current.Id, Language.Current);
        if (_loadedDetails == requested) return;

        ErrorMessage = null;
        if ((Details as RecipeDetailsDto)?.Id != requested.Id) Details = null;

        RecipeDetailsDto? details = await api.GetRecipeDetailsAsync(requested.Id);
        if (Current?.Id != requested.Id || !Equals(Language.Current, requested.Language)) return;

        if (details is null)
        {
            ErrorMessage = "Could not load this recipe from the API.";
            return;
        }

        details.RecipeSteps = details.RecipeSteps.OrderBy(step => step.StepNumber).ToList();
        Details = details;
        _loadedDetails = requested;
    }
}
