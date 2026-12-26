namespace Pinula.WASM.Services;

public class UnpackDraft
{
    public List<UnpackedItem> Items { get; set; } = [];
    public HashSet<Guid> ReturnedIds { get; set; } = [];

    public bool IsEmpty => Items.Count == 0 && ReturnedIds.Count == 0;

    public UnpackedItem Add(UnpackedItem item)
    {
        var existing = Items.FirstOrDefault(i => i.IsSameStock(item));
        if (existing is null)
        {
            Items.Add(item);
            return item;
        }

        existing.Quantity += item.Quantity;
        return existing;
    }
}
