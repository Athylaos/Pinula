namespace Pinula.Shared.DTOs;

public class ShoppingUnpackDto
{
    public List<InventoryItemCreateDto> Items { get; set; } = [];
    public List<Guid> ReturnedIds { get; set; } = [];
}
