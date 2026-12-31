using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Pinula.Admin.Data;
using Pinula.Admin.Services;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.ViewModels;

public class IngredientsViewModel(
    IngredientQueue queue,
    IIngredientApiClient api,
    ReviewLanguage language,
    LocalPhotos images,
    ImageGenerator generator) : ReviewViewModel(queue, language, images, generator)
{
    protected override IOrderedEnumerable<QueuedItem> Sort(IOrderedEnumerable<QueuedItem> items) => items
        .ThenByDescending(item => ((QueuedIngredient)item).RecipeCount)
        .ThenByDescending(item => ((QueuedIngredient)item).Popularity);

    protected override Task<GeneralResponse> SavePhotoAsync(Guid id, Stream photo, string photoName) =>
        api.AdminSetIngredientPhotoAsync(id, photo, photoName, "image/jpeg");

    protected override Task LoadDetailsAsync()
    {
        Details = Current;
        return Task.CompletedTask;
    }
}
