namespace Pinula.API.Extensions;

public static class QuantityExtensions
{
    public static decimal RoundQuantity(this decimal quantity) => Math.Round(quantity, 3, MidpointRounding.AwayFromZero);
}
