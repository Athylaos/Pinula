using Pinula.Shared.DTOs;

namespace Pinula.API.Interface;

public interface IBarcodeLookupService
{
    Task<BarcodeLookupResponse> LookupAsync(string barcode, Guid userId, string imageBaseUrl, string lang);
}
