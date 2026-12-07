using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Mapster;
using Pinula.API;
using Pinula.API.Context;
using Pinula.API.Extensions;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

public class MealPlanBackendService : IMealPlanBackendService
{
    private readonly PinulaDbContext _db;
    private readonly ILogger<MealPlanBackendService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly IGroupLock _groupLock;

    public MealPlanBackendService(PinulaDbContext db, ILogger<MealPlanBackendService> logger, TimeProvider timeProvider, IGroupLock groupLock)
    {
        _db = db;
        _logger = logger;
        _timeProvider = timeProvider;
        _groupLock = groupLock;
    }

    public async Task<(IResult AuthResult, Guid GroupId)> ValidateAuthUserInGroup(ClaimsPrincipal user)
    {
        var (authResult, _, groupDb) = await HelperFunctions.AuthUserInGroup(user, _db);
        return (authResult, groupDb?.Id ?? Guid.Empty);
    }

    public async Task<MealPlanPreviewDto?> GetMealPlanAsync(Guid groupId, Guid id, string baseUrl, string lang)
    {
        var mealPlanDb = await _db.MealPlans
            .AsNoTracking()
            .Include(mp => mp.Recipe)
            .Include(mp => mp.MealPlanIngredients).ThenInclude(i => i.Unit)
            .Include(mp => mp.MealPlanIngredients).ThenInclude(i => i.Ingredient)
            .Include(mp => mp.Users)
            .FirstOrDefaultAsync(mp => mp.Id == id && mp.GroupId == groupId);

        if (mealPlanDb is null || mealPlanDb.Recipe is null) return null;

        var mealplan = mealPlanDb.AdaptWithLangAndBaseUrl<MealPlanPreviewDto>(baseUrl, lang);

        if (mealplan.Ingredients != null && mealplan.Ingredients.Any())
        {
            var ingredientIds = mealplan.Ingredients.Select(i => i.IngredientId).Distinct().ToList();

            var inventoryItemsDb = await _db.InventoryItems
                .AsNoTracking()
                .Include(i => i.Ingredient)
                .Include(i => i.Allocations)
                .Where(i => i.GroupId == groupId &&
                            (ingredientIds.Contains(i.IngredientId) ||
                            (i.Ingredient.BaseIngredientId.HasValue && ingredientIds.Contains(i.Ingredient.BaseIngredientId.Value))))
                .ToListAsync();

            foreach (var ingredient in mealplan.Ingredients)
            {
                var inventoryIngredients = inventoryItemsDb.Where(i =>
                    i.IngredientId == ingredient.IngredientId ||
                    i.Ingredient.BaseIngredientId == ingredient.IngredientId);

                decimal totalFreeGrams = 0;
                foreach (var invItem in inventoryIngredients)
                {
                    var allocatedGrams = invItem.Allocations?.Sum(a => a.AllocatedQuantityInGrams) ?? 0;
                    var freeGrams = invItem.QuantityInGrams - allocatedGrams;
                    if (freeGrams > 0)
                    {
                        totalFreeGrams += freeGrams;
                    }
                }

                ingredient.QuantityInInventory = totalFreeGrams > 0 && ingredient.ConversionFactor > 0
                    ? totalFreeGrams / ingredient.ConversionFactor
                    : 0;
            }
        }

        return mealplan;
    }

    public async Task<List<MealPlanPreviewDto>> GetMealPlansAsync(Guid groupId, DateTime fromDate, DateTime toDate, string baseUrl, string lang)
    {
        var imageBaseUrl = $"{baseUrl}/images/recipes/";
        var defaultImage = ImageConstants.DefaultRecipe;

        var userImageBaseUrl = $"{baseUrl}/images/avatars/";
        var userDefaultImage = ImageConstants.DefaultAvatar;

        DateTime utcFromDate = DateTime.SpecifyKind(fromDate, DateTimeKind.Utc);
        DateTime utcToDate = DateTime.SpecifyKind(toDate, DateTimeKind.Utc);

        return await _db.MealPlans
            .AsNoTracking()
            .Where(mp => mp.GroupId == groupId && mp.Date.Date.ToUniversalTime() >= utcFromDate.Date && mp.Date.Date.ToUniversalTime() <= utcToDate.Date)
            .OrderBy(mp => mp.Date)
            .ThenBy(mp => mp.MealType)
            .Select(mp => new MealPlanPreviewDto
            {
                Id = mp.Id,
                Date = DateOnly.FromDateTime(mp.Date),
                MealType = mp.MealType,
                Servings = mp.Servings,
                RecipeId = mp.RecipeId,
                IsCooked = mp.IsCooked,
                RecipeName = mp.Recipe.Titles.GetValueOrDefault(lang) ?? mp.Recipe.Titles.GetValueOrDefault("en") ?? "Recipe title",
                RecipePhotoUrl = $"{imageBaseUrl}{(string.IsNullOrWhiteSpace(mp.Recipe.PhotoUrl) ? defaultImage : mp.Recipe.PhotoUrl)}",
                UsersPreviews = mp.Users.Select(u => new UserDisplayDto
                {
                    Id = u.Id,
                    Name = u.Name,
                    Surname = u.Surname,
                    AvatarUrl = $"{userImageBaseUrl}{(string.IsNullOrWhiteSpace(u.AvatarUrl) ? userDefaultImage : u.AvatarUrl)}",
                }).ToList(),
                Ingredients = mp.MealPlanIngredients.Select(i => new RecipeIngredientPreviewDto
                {
                    IngredientId = i.IngredientId,
                    IngredientName = i.Ingredient.Names.GetValueOrDefault(lang) ?? i.Ingredient.Names.GetValueOrDefault("en") ?? "Ingredient name",
                    Quantity = i.Quantity,
                    UnitId = i.UnitId,
                    UnitName = i.Unit.Names.GetValueOrDefault(lang) ?? i.Unit.Names.GetValueOrDefault("en") ?? "Unit",
                }).ToList(),
            }).ToListAsync();
    }

    public Task<GeneralResponse> CreateMealPlanAsync(Guid groupId, MealPlanCreateDto dto) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => CreateMealPlanCoreAsync(groupId, dto));

    private async Task<GeneralResponse> CreateMealPlanCoreAsync(Guid groupId, MealPlanCreateDto dto)
    {
        var users = await _db.Users.Where(u => dto.UsersId.Contains(u.Id) && u.GroupId == groupId).ToListAsync();
        if (!users.Any()) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "At least one user from the group has to be selected.", ErrorCode = ApiErrors.MealPlan.NoUsersSelected };

        var ingredientIds = dto.Ingredients.Select(i => i.Ingredient.Id).Distinct().ToList();
        var unitIds = dto.Ingredients.Select(i => i.Unit.Id).Distinct().ToList();

        var existingIngredients = await _db.Ingredients.Where(i => ingredientIds.Contains(i.Id)).ToListAsync();
        if (existingIngredients.Count != ingredientIds.Count) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Some ingredients do not exist.", ErrorCode = ApiErrors.MealPlan.IngredientNotFound };

        var existingUnits = await _db.Units.Where(u => unitIds.Contains(u.Id)).ToListAsync();
        if (!unitIds.All(unitId => existingUnits.Any(eu => eu.Id == unitId))) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Some units do not exist.", ErrorCode = ApiErrors.MealPlan.UnitNotFound };

        var conversionFactors = await GetConversionFactorsAsync(dto.Ingredients.Select(i => (i.Ingredient.Id, i.Unit.Id)).ToList());

        var newMPId = Guid.NewGuid();
        var mealPlan = new MealPlan
        {
            Id = newMPId,
            Date = DateTime.SpecifyKind(dto.Date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc),
            MealType = dto.MealType,
            RecipeId = dto.RecipeId,
            GroupId = groupId,
            Servings = dto.Servings,
            Users = users,
            MealPlanIngredients = dto.Ingredients.Select(i => new MealPlanIngredient
            {
                Id = Guid.NewGuid(),
                MealPlanId = newMPId,
                IngredientId = i.Ingredient.Id,
                UnitId = i.Unit.Id,
                ConversionFactor = conversionFactors.GetValueOrDefault((i.Ingredient.Id, i.Unit.Id)),
                Quantity = i.Quantity
            }).ToList()
        };

        _db.MealPlans.Add(mealPlan);

        var demands = mealPlan.MealPlanIngredients.Select(mpi =>
        {
            var dbIngredient = existingIngredients.First(i => i.Id == mpi.IngredientId);
            return new IngredientDemand(mpi, dbIngredient.ShoppingCategoryId);
        }).ToList();

        await AllocateInventoryAsync(groupId, demands);

        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 201, Id = newMPId, Message = "Meal plan created" };
    }

    public Task<GeneralResponse> DeleteMealPlanAsync(Guid groupId, Guid id) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => DeleteMealPlanCoreAsync(groupId, id));

    private async Task<GeneralResponse> DeleteMealPlanCoreAsync(Guid groupId, Guid id)
    {
        var mealPlan = await _db.MealPlans.Include(mp => mp.MealPlanIngredients).FirstOrDefaultAsync(mp => mp.Id == id && mp.GroupId == groupId);
        if (mealPlan is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Meal plan not found", ErrorCode = ApiErrors.MealPlan.NotFound };

        var mpiIds = mealPlan.MealPlanIngredients.Select(mpi => mpi.Id).ToList();

        if (mpiIds.Any())
        {
            var allocations = await _db.InventoryMealPlanAllocations.Where(a => mpiIds.Contains(a.MealPlanIngredientId)).ToListAsync();
            if (allocations.Any()) _db.InventoryMealPlanAllocations.RemoveRange(allocations);

            var shoppingListItems = await _db.ShoppingListItems
                .Where(si => si.MealPlanIngredientId.HasValue && mpiIds.Contains(si.MealPlanIngredientId.Value) && !si.IsPurchased)
                .ToListAsync();

            if (shoppingListItems.Any()) _db.ShoppingListItems.RemoveRange(shoppingListItems);
        }

        _db.MealPlans.Remove(mealPlan);
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Meal plan deleted" };
    }

    public Task<GeneralResponse> UpdateMealPlanAsync(Guid groupId, Guid id, MealPlanUpdateDto dto) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => UpdateMealPlanCoreAsync(groupId, id, dto));

    private async Task<GeneralResponse> UpdateMealPlanCoreAsync(Guid groupId, Guid id, MealPlanUpdateDto dto)
    {
        var mealPlan = await _db.MealPlans
            .Include(mp => mp.Users)
            .Include(mp => mp.MealPlanIngredients)
            .FirstOrDefaultAsync(mp => mp.Id == id && mp.GroupId == groupId);

        if (mealPlan is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Meal plan not found", ErrorCode = ApiErrors.MealPlan.NotFound };

        var newUsers = await _db.Users.Where(u => dto.UsersIds.Contains(u.Id) && u.GroupId == groupId).ToListAsync();
        if (!newUsers.Any()) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "At least one user must be selected.", ErrorCode = ApiErrors.MealPlan.NoUsersSelected };
        if (!dto.Ingredients.Any()) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "At least one ingredient must be selected.", ErrorCode = ApiErrors.MealPlan.NoIngredientsSelected };

        var ingredientIds = dto.Ingredients.Select(i => i.Ingredient.Id).Distinct().ToList();
        var unitIds = dto.Ingredients.Select(i => i.Unit.Id).Distinct().ToList();

        var existingIngredients = await _db.Ingredients.Where(i => ingredientIds.Contains(i.Id)).ToListAsync();
        if (existingIngredients.Count != ingredientIds.Count) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Some ingredients do not exist.", ErrorCode = ApiErrors.MealPlan.IngredientNotFound };

        var existingUnits = await _db.Units.Where(u => unitIds.Contains(u.Id)).ToListAsync();
        if (!unitIds.All(unitId => existingUnits.Any(eu => eu.Id == unitId))) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Some units do not exist.", ErrorCode = ApiErrors.MealPlan.UnitNotFound };

        var conversionFactors = await GetConversionFactorsAsync(dto.Ingredients.Select(i => (i.Ingredient.Id, i.Unit.Id)).ToList());

        var mpiToAllocate = new List<MealPlanIngredient>();
        var removedAllocationIds = new HashSet<Guid>();

        foreach (var mpi in mealPlan.MealPlanIngredients.ToList())
        {
            var dtoIngredient = dto.Ingredients.FirstOrDefault(i => i.Ingredient.Id == mpi.IngredientId);

            if (dtoIngredient is null)
            {
                var allocations = await _db.InventoryMealPlanAllocations.Where(a => a.MealPlanIngredientId == mpi.Id).ToListAsync();
                _db.InventoryMealPlanAllocations.RemoveRange(allocations);
                removedAllocationIds.UnionWith(allocations.Select(a => a.Id));

                var shoppingItems = await _db.ShoppingListItems.Where(s => s.MealPlanIngredientId == mpi.Id && !s.IsPurchased).ToListAsync();
                _db.ShoppingListItems.RemoveRange(shoppingItems);

                _db.MealPlanIngredients.Remove(mpi);
            }
            else
            {
                if (mpi.Quantity != dtoIngredient.Quantity || mpi.UnitId != dtoIngredient.Unit.Id)
                {
                    var allocations = await _db.InventoryMealPlanAllocations.Where(a => a.MealPlanIngredientId == mpi.Id).ToListAsync();
                    _db.InventoryMealPlanAllocations.RemoveRange(allocations);
                    removedAllocationIds.UnionWith(allocations.Select(a => a.Id));

                    var shoppingItems = await _db.ShoppingListItems.Where(s => s.MealPlanIngredientId == mpi.Id && !s.IsPurchased).ToListAsync();
                    _db.ShoppingListItems.RemoveRange(shoppingItems);

                    mpi.ConversionFactor = conversionFactors.GetValueOrDefault((mpi.IngredientId, dtoIngredient.Unit.Id));
                    mpi.Quantity = dtoIngredient.Quantity;
                    mpi.UnitId = dtoIngredient.Unit.Id;

                    mpiToAllocate.Add(mpi);
                }
            }
        }

        foreach (var ingredientDto in dto.Ingredients)
        {
            if (!mealPlan.MealPlanIngredients.Any(mpi => mpi.IngredientId == ingredientDto.Ingredient.Id))
            {
                var newMPI = new MealPlanIngredient
                {
                    Id = Guid.NewGuid(),
                    MealPlanId = mealPlan.Id,
                    IngredientId = ingredientDto.Ingredient.Id,
                    UnitId = ingredientDto.Unit.Id,
                    ConversionFactor = conversionFactors.GetValueOrDefault((ingredientDto.Ingredient.Id, ingredientDto.Unit.Id)),
                    Quantity = ingredientDto.Quantity
                };
                _db.MealPlanIngredients.Add(newMPI);
                mpiToAllocate.Add(newMPI);
            }
        }

        mealPlan.Date = DateTime.SpecifyKind(dto.Date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        mealPlan.MealType = dto.MealType;
        mealPlan.Servings = dto.Servings;
        mealPlan.Users = newUsers;

        var demands = mpiToAllocate.Select(mpi =>
        {
            var dbIngredient = existingIngredients.First(i => i.Id == mpi.IngredientId);
            return new IngredientDemand(mpi, dbIngredient.ShoppingCategoryId);
        }).ToList();

        await AllocateInventoryAsync(groupId, demands, removedAllocationIds);

        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Meal plan updated successfully" };
    }

    private async Task<Dictionary<(Guid IngredientId, Guid UnitId), decimal>> GetConversionFactorsAsync(IReadOnlyCollection<(Guid IngredientId, Guid UnitId)> pairs)
    {
        var ingredientIds = pairs.Select(p => p.IngredientId).Distinct().ToList();
        var unitIds = pairs.Select(p => p.UnitId).Distinct().ToList();

        return await _db.IngredientUnits
            .AsNoTracking()
            .Where(iu => ingredientIds.Contains(iu.IngredientId) && unitIds.Contains(iu.UnitId))
            .ToDictionaryAsync(iu => (iu.IngredientId, iu.UnitId), iu => iu.AmountInGrams);
    }

    private sealed record IngredientDemand(MealPlanIngredient Ingredient, Guid ShoppingCategoryId);

    private async Task AllocateInventoryAsync(Guid groupId, IReadOnlyCollection<IngredientDemand> demands, ISet<Guid>? removedAllocationIds = null)
    {
        if (demands.Count == 0) return;

        var ingredientIds = demands.Select(d => d.Ingredient.IngredientId).Distinct().ToList();

        var inventoryItems = await _db.InventoryItems
            .Include(ii => ii.Ingredient)
            .Include(ii => ii.Allocations)
            .Where(ii => ii.GroupId == groupId &&
                         (ingredientIds.Contains(ii.IngredientId) ||
                          (ii.Ingredient.BaseIngredientId.HasValue && ingredientIds.Contains(ii.Ingredient.BaseIngredientId.Value))))
            .ToListAsync();

        var allocator = new FefoAllocator(inventoryItems, removedAllocationIds, _timeProvider);

        foreach (var (ingredient, shoppingCategoryId) in demands)
        {
            var candidates = inventoryItems
                .Where(ii => ii.IngredientId == ingredient.IngredientId || ii.Ingredient.BaseIngredientId == ingredient.IngredientId)
                .ToList();

            var outcome = allocator.Allocate(ingredient.Id, candidates, ingredient.Quantity * ingredient.ConversionFactor);
            _db.InventoryMealPlanAllocations.AddRange(outcome.Allocations);

            if (outcome.ShortfallGrams > 0)
            {
                _db.ShoppingListItems.Add(new ShoppingListItem
                {
                    Id = Guid.NewGuid(),
                    GroupId = groupId,
                    IngredientId = ingredient.IngredientId,
                    UnitId = ingredient.UnitId,
                    Quantity = outcome.ShortfallGrams / ingredient.ConversionFactor,
                    QuantityInGrams = outcome.ShortfallGrams,
                    ShoppingCategoryId = shoppingCategoryId,
                    IsPurchased = false,
                    MealPlanIngredientId = ingredient.Id
                });
            }
        }
    }

    public Task<GeneralResponse> MarkAsCookedAsync(Guid groupId, Guid id) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => MarkAsCookedCoreAsync(groupId, id));

    private async Task<GeneralResponse> MarkAsCookedCoreAsync(Guid groupId, Guid id)
    {
        var mealPlan = await _db.MealPlans.Include(mp => mp.MealPlanIngredients).FirstOrDefaultAsync(mp => mp.Id == id && mp.GroupId == groupId);

        if (mealPlan is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Meal plan not found", ErrorCode = ApiErrors.MealPlan.NotFound };
        if (mealPlan.IsCooked) return new GeneralResponse { Successful = false, StatusCode = 409, Message = "Meal plan already marked as cooked.", ErrorCode = ApiErrors.MealPlan.AlreadyCooked };

        mealPlan.IsCooked = true;
        var ingredientIds = mealPlan.MealPlanIngredients.Select(i => i.Id).ToList();

        if (ingredientIds.Any())
        {
            var allocations = await _db.InventoryMealPlanAllocations
                .Include(a => a.InventoryItem)
                .Where(a => ingredientIds.Contains(a.MealPlanIngredientId))
                .ToListAsync();

            foreach (var allocation in allocations)
            {
                var item = allocation.InventoryItem;
                if (item is not null)
                {
                    if (item.QuantityInGrams > 0 && item.Quantity > 0)
                    {
                        var gramsPerUnit = item.QuantityInGrams / item.Quantity;
                        if (gramsPerUnit > 0)
                        {
                            item.Quantity -= allocation.AllocatedQuantityInGrams / gramsPerUnit;
                        }
                    }

                    item.QuantityInGrams -= allocation.AllocatedQuantityInGrams;

                    if (item.QuantityInGrams <= 0.001m || item.Quantity <= 0.001m)
                    {
                        _db.InventoryItems.Remove(item);
                    }
                }

                _db.InventoryMealPlanAllocations.Remove(allocation);
            }

            var oldShoppingListItems = await _db.ShoppingListItems
                .Where(i => i.MealPlanIngredientId.HasValue && ingredientIds.Contains(i.MealPlanIngredientId.Value))
                .ToListAsync();

            _db.ShoppingListItems.RemoveRange(oldShoppingListItems);
        }

        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Meal plan marked as cooked" };
    }

    public async Task<GeneralResponse> CreateGroupAsync(Guid userId, GroupCreateDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name)) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Invalid group name", ErrorCode = ApiErrors.Validation.RequiredFields };

        var userDb = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (userDb is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "User not found", ErrorCode = ApiErrors.Http.NotFound };
        if (userDb.GroupId is not null) return new GeneralResponse { Successful = false, StatusCode = 409, Message = "User is already in group", ErrorCode = ApiErrors.Group.AlreadyInGroup };

        var rawCode = Guid.NewGuid().ToString().Replace("-", "").Substring(0, 12).ToUpper();
        var inviteCode = $"{rawCode.Substring(0, 4)}-{rawCode.Substring(4, 4)}-{rawCode.Substring(8, 4)}";

        var newGroup = new Group
        {
            Id = Guid.NewGuid(),
            Name = dto.Name.Trim(),
            InviteCode = inviteCode
        };

        _db.Groups.Add(newGroup);
        userDb.GroupId = newGroup.Id;
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 201, Id = newGroup.Id, Message = "Group created" };
    }

    public async Task<GeneralResponse> JoinGroupAsync(Guid userId, string code)
    {
        var userDb = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (userDb is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "User not found", ErrorCode = ApiErrors.Http.NotFound };
        if (userDb.GroupId is not null) return new GeneralResponse { Successful = false, StatusCode = 409, Message = "User is already in group", ErrorCode = ApiErrors.Group.AlreadyInGroup };

        var group = await _db.Groups.FirstOrDefaultAsync(g => g.InviteCode.Replace("-", "").ToLower() == code.Replace("-", "").Trim().ToLower());
        if (group is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Invalid invitation code", ErrorCode = ApiErrors.Group.InvalidInviteCode };

        userDb.GroupId = group.Id;
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Successfully joined group" };
    }

    public async Task<GroupDetailDto?> GetMyGroupAsync(Guid userId)
    {
        var userDb = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (userDb?.GroupId is null) return null;

        return await _db.Groups
            .AsNoTracking()
            .Where(g => g.Id == userDb.GroupId)
            .Select(g => new GroupDetailDto { Id = g.Id, Name = g.Name, InviteCode = g.InviteCode })
            .FirstOrDefaultAsync();
    }

    public async Task<GeneralResponse> LeaveGroupAsync(Guid userId)
    {
        var userDb = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (userDb is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "User not found", ErrorCode = ApiErrors.Http.NotFound };

        var groupId = userDb.GroupId;
        if (groupId is null) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "User is not in a group", ErrorCode = ApiErrors.Group.NotInGroup };

        userDb.GroupId = null;

        if (!await _db.Users.AnyAsync(u => u.GroupId == groupId && u.Id != userId))
        {
            var groupToDelete = await _db.Groups.FirstOrDefaultAsync(g => g.Id == groupId);
            if (groupToDelete is not null)
            {
                _db.Groups.Remove(groupToDelete);
            }
        }

        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Successfully left group" };
    }

    public async Task<List<UserDisplayDto>> GetGroupMembersAsync(Guid groupId, string baseUrl)
    {
        var userImageBaseUrl = $"{baseUrl}/images/avatars/";
        var userDefaultImage = ImageConstants.DefaultAvatar;

        return await _db.Users
            .AsNoTracking()
            .Where(u => u.GroupId == groupId)
            .Select(u => new UserDisplayDto
            {
                Id = u.Id,
                Name = u.Name,
                Surname = u.Surname,
                AvatarUrl = $"{userImageBaseUrl}{(string.IsNullOrWhiteSpace(u.AvatarUrl) ? userDefaultImage : u.AvatarUrl)}",
            }).ToListAsync();
    }

    public async Task<GeneralResponse> RenameGroupAsync(Guid groupId, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Invalid group name", ErrorCode = ApiErrors.Validation.RequiredFields };

        var groupDb = await _db.Groups.FirstOrDefaultAsync(g => g.Id == groupId);
        if (groupDb is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Group not found", ErrorCode = ApiErrors.Http.NotFound };

        groupDb.Name = name.Trim();
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Group renamed successfully" };
    }
}
