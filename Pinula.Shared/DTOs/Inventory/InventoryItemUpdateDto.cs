namespace Pinula.Shared.DTOs;

public class InventoryItemUpdateDto
{
    public Guid Id { get; set; }

    public decimal? Quantity { get; set; }

    public Guid? UnitId { get; set; }

    public DateTime? ExpirationDate { get; set; }

    public bool ClearExpirationDate { get; set; }

    public decimal? SetAsideGrams { get; set; }
}
