using Pinula.Shared.DTOs;

using System;
using System.Collections.Generic;
using System.Text;

namespace Pinula.Shared.Interface
{
    public interface IMealPlanApiClient
    {
        Task<List<MealPlanPreviewDto>?> GetMyGroupMealPlansAsync(DateTime fromDate, DateTime toDate);
        Task<MealPlanPreviewDto?> GetMealPlanAsync(Guid id);
        Task<GeneralResponse> AddRecipeToPlanAsync(MealPlanCreateDto dto);
        Task<GeneralResponse> RemoveRecipeFromPlanAsync(Guid mealPlanId);
        Task<GeneralResponse> UpdateMealPlanAsync(MealPlanUpdateDto dto);
        Task<GeneralResponse> MarkAsCookedAsync(Guid id);
        Task<List<AllocationProposalDto>?> GetAllocationProposalAsync(Guid id);
        Task<GeneralResponse> ConfirmAllocationsAsync(Guid id, AllocationConfirmDto dto);

        Task<GeneralResponse> CreateGroupAsync(GroupCreateDto dto);
        Task<GeneralResponse> JoinGroupAsync(string code);
        Task<GeneralResponse> RenameGroupAsync(string name);
        Task<GroupDetailDto?> GetMyGroupAsync();
        Task<GeneralResponse> LeaveGroupAsync();
        Task<List<UserDisplayDto>> GetMembersAsync();
    }
}
