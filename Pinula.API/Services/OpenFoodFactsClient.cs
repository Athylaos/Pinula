using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

using Pinula.API.Interface;

namespace Pinula.API.Services;

public class OpenFoodFactsClient(HttpClient httpClient) : IOpenFoodFactsClient
{
    private const string Fields =
        "lang,product_name,product_name_cs,product_name_en,brands,quantity,categories_tags,allergens_tags,labels_tags," +
        "ingredients_analysis_tags,nutriments,nutriscore_grade,nova_group,image_front_url," +
        "product_quantity,product_quantity_unit,serving_quantity,serving_quantity_unit";

    public async Task<OffProduct?> GetProductAsync(string barcode)
    {
        using var response = await httpClient.GetAsync($"api/v2/product/{barcode}?fields={Fields}");
        if (response.StatusCode == HttpStatusCode.NotFound) return null;

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<OffResponse>())?.Product;
    }

    private sealed record OffResponse([property: JsonPropertyName("product")] OffProduct? Product);
}

public class OffProduct
{
    [JsonPropertyName("lang")] public string? Language { get; set; }
    [JsonPropertyName("product_name")] public string? Name { get; set; }
    [JsonPropertyName("product_name_cs")] public string? NameCs { get; set; }
    [JsonPropertyName("product_name_en")] public string? NameEn { get; set; }
    [JsonPropertyName("brands")] public string? Brands { get; set; }
    [JsonPropertyName("quantity")] public string? Quantity { get; set; }
    [JsonPropertyName("image_front_url")] public string? ImageUrl { get; set; }
    [JsonPropertyName("nutriscore_grade")] public string? NutriScore { get; set; }
    [JsonPropertyName("nova_group")] public JsonElement Nova { get; set; }

    [JsonPropertyName("categories_tags")] public List<string>? Categories { get; set; }
    [JsonPropertyName("allergens_tags")] public List<string>? Allergens { get; set; }
    [JsonPropertyName("labels_tags")] public List<string>? Labels { get; set; }
    [JsonPropertyName("ingredients_analysis_tags")] public List<string>? Analysis { get; set; }

    [JsonPropertyName("nutriments")] public JsonElement Nutriments { get; set; }
    [JsonPropertyName("product_quantity")] public JsonElement PackageQuantity { get; set; }
    [JsonPropertyName("product_quantity_unit")] public string? PackageUnit { get; set; }
    [JsonPropertyName("serving_quantity")] public JsonElement ServingQuantity { get; set; }
    [JsonPropertyName("serving_quantity_unit")] public string? ServingUnit { get; set; }

    public decimal? Nutrient(string name) =>
        Nutriments.ValueKind == JsonValueKind.Object && Nutriments.TryGetProperty($"{name}_100g", out var value) ? ToDecimal(value) : null;

    public static decimal? ToDecimal(JsonElement value)
    {
        var text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString(),
            _ => null
        };

        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    }
}
