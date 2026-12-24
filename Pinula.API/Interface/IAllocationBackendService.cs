using Pinula.Shared.DTOs;

namespace Pinula.API.Interface;

public interface IAllocationBackendService
{
    Task<List<WaitingMealDto>?> GetWaitingMealsAsync(Guid groupId, Guid inventoryItemId, string lang);

    Task<GeneralResponse> ReduceAllocationAsync(Guid groupId, Guid id, AllocationUpdateDto dto);

    Task<GeneralResponse> MoveAllocationAsync(Guid groupId, Guid id, AllocationMoveDto dto);
}
