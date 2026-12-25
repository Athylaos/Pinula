namespace Pinula.Shared.DTOs;

public class ShoppingItemsPurchasedDto
{
    public List<Guid> Ids { get; set; } = [];
    public bool IsPurchased { get; set; }
}
