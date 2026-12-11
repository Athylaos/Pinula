using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.API.Services;

public class UnitBackendService : IUnitBackendService
{
    private readonly PinulaDbContext _db;
    private readonly ILogger<UnitBackendService> _logger;

    public UnitBackendService(PinulaDbContext db, ILogger<UnitBackendService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<List<UnitPreviewDto>> GetServingUnitsAsync(string lang)
    {
        return await _db.Units.AsNoTracking()
            .Where(u => u.IsServingUnit)
            .Select(u => new UnitPreviewDto
            {
                Id = u.Id,
                Code = u.Code,
                Name = u.Names.GetValueOrDefault(lang) ?? u.Names.GetValueOrDefault("en") ?? "UnitName"
            })
            .ToListAsync();
    }

    public async Task<List<UnitPreviewDto>> GetUnitsAsync(string lang)
    {
        return await _db.Units.AsNoTracking()
            .Select(u => new UnitPreviewDto
            {
                Id = u.Id,
                Code = u.Code,
                Name = u.Names.GetValueOrDefault(lang) ?? u.Names.GetValueOrDefault("en") ?? "UnitName"
            })
            .ToListAsync();
    }

    public async Task<List<UnitDto>> GetAdminUnitsAsync()
    {
        return await _db.Units.AsNoTracking()
            .Select(u => new UnitDto
            {
                Id = u.Id,
                Code = u.Code,
                Names = u.Names,
                IsServingUnit = u.IsServingUnit
            })
            .ToListAsync();
    }

    public async Task<GeneralResponse> CreateUnitAsync(UnitDto dto)
    {
        var code = dto.Code?.Trim();
        var nameEn = dto.Names?.GetValueOrDefault("en")?.Trim();
        var nameCs = dto.Names?.GetValueOrDefault("cs")?.Trim();

        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(nameEn) || string.IsNullOrEmpty(nameCs))
            return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Unit code and names are mandatory.", ErrorCode = ApiErrors.Unit.InvalidData };

        var codeLower = code.ToLower();
        if (await _db.Units.AnyAsync(u => u.Code.ToLower() == codeLower))
            return new GeneralResponse { Successful = false, StatusCode = 409, Message = "A unit with this code already exists.", ErrorCode = ApiErrors.Unit.CodeAlreadyExists };

        try
        {
            var newUnit = new Unit
            {
                Id = Guid.NewGuid(),
                Code = code,
                Names = new Dictionary<string, string> { ["en"] = nameEn, ["cs"] = nameCs },
                IsServingUnit = dto.IsServingUnit
            };

            _db.Units.Add(newUnit);
            await _db.SaveChangesAsync();

            return new GeneralResponse { Successful = true, StatusCode = 201, Id = newUnit.Id, Message = "Unit created successfully." };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while creating unit with code {Code}", code);
            return ServerErrorResponse("An error occurred while creating the unit.");
        }
    }

    public async Task<GeneralResponse> DeleteUnitAsync(Guid id)
    {
        var unit = await _db.Units.FirstOrDefaultAsync(u => u.Id == id);
        if (unit is null)
            return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found.", ErrorCode = ApiErrors.Unit.NotFound };

        if (await IsUnitInUseAsync(id))
            return new GeneralResponse { Successful = false, StatusCode = 409, Message = "The unit is in use and cannot be deleted.", ErrorCode = ApiErrors.Unit.InUse };

        try
        {
            _db.Units.Remove(unit);
            await _db.SaveChangesAsync();

            return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Unit deleted successfully." };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while deleting unit {UnitId}", id);
            return ServerErrorResponse("An error occurred while deleting the unit.");
        }
    }

    private async Task<bool> IsUnitInUseAsync(Guid id) =>
        await _db.IngredientUnits.AnyAsync(iu => iu.UnitId == id)
        || await _db.Ingredients.AnyAsync(i => i.DefaultUnitId == id)
        || await _db.Recipes.AnyAsync(r => r.ServingUnitId == id)
        || await _db.RecipeIngredients.AnyAsync(ri => ri.UnitId == id)
        || await _db.MealPlanIngredients.AnyAsync(mi => mi.UnitId == id)
        || await _db.InventoryItems.AnyAsync(ii => ii.UnitId == id)
        || await _db.ShoppingListItems.AnyAsync(si => si.UnitId == id);

    private static GeneralResponse ServerErrorResponse(string message) =>
        new() { Successful = false, StatusCode = 500, Message = message, ErrorCode = ApiErrors.Http.Server };
}
