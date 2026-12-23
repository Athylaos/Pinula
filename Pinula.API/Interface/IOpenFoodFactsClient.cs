using Pinula.API.Services;

namespace Pinula.API.Interface;

public interface IOpenFoodFactsClient
{
    Task<OffProduct?> GetProductAsync(string barcode);
}
