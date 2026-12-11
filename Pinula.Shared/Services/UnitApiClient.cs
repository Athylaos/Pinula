using System.Net.Http.Json;

using Microsoft.Extensions.Logging;

using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Shared.Services
{
    public class UnitApiClient : IUnitApiClient
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<UnitApiClient> _logger;
        private const string BaseUrl = "units";

        public UnitApiClient(HttpClient httpClient, ILogger<UnitApiClient> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<List<UnitPreviewDto>> GetAllServingUnitsAsync()
        {
            try
            {
                var response = await _httpClient.GetFromJsonAsync<List<UnitPreviewDto>>($"{BaseUrl}/getServing");
                return response ?? new List<UnitPreviewDto>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while getting serving units.");
                return new List<UnitPreviewDto>();
            }
        }

        public async Task<List<UnitPreviewDto>> GetAllUnitsAsync()
        {
            try
            {
                var response = await _httpClient.GetFromJsonAsync<List<UnitPreviewDto>>($"{BaseUrl}/get");
                return response ?? new List<UnitPreviewDto>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while getting all units.");
                return new List<UnitPreviewDto>();
            }
        }

        public async Task<List<UnitDto>> GetAllUnitsAdminAsync()
        {
            try
            {
                var response = await _httpClient.GetFromJsonAsync<List<UnitDto>>($"{BaseUrl}/getAdmin");
                return response ?? new List<UnitDto>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while getting admin units.");
                return new List<UnitDto>();
            }
        }

        public async Task<GeneralResponse> CreateUnitAsync(UnitDto unit)
        {
            if (string.IsNullOrWhiteSpace(unit.Code)
                || string.IsNullOrWhiteSpace(unit.Names.GetValueOrDefault("en"))
                || string.IsNullOrWhiteSpace(unit.Names.GetValueOrDefault("cs")))
                return new GeneralResponse { StatusCode = 400, ErrorCode = ApiErrors.Unit.InvalidData };

            return await ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/create", unit), _logger, "creating unit");
        }

        public Task<GeneralResponse> DeleteUnitAsync(Guid unitId) =>
            ApiRequest.SendAsync(() => _httpClient.DeleteAsync($"{BaseUrl}/{unitId}"), _logger, "deleting unit");
    }
}
