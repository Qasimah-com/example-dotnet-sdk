using System.Text.Json;
using System.Text.Json.Nodes;

namespace DemoMerchantServer;

internal sealed record Product(string Id, string Sku, decimal Price, string NameAr, string NameEn)
{
    public string Name(string language) => language == "en" ? NameEn : NameAr;
}

internal sealed record BasketLine(Product Product, int Quantity, decimal TotalAmount);

internal sealed record Basket(IReadOnlyList<BasketLine> Lines, decimal Shipping, decimal Total);

internal sealed class Catalogue
{
    private readonly Dictionary<string, Product> _byId;
    private readonly long _shippingHalalas;

    private Catalogue(JsonNode products, Dictionary<string, Product> byId, long shippingHalalas)
    {
        Products = products;
        _byId = byId;
        _shippingHalalas = shippingHalalas;
    }

    public JsonNode Products { get; }

    public static Catalogue Load(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))
            ?? throw new InvalidDataException($"{path} is empty");
        var products = root["products"] ?? throw new InvalidDataException($"{path} has no products");
        var byId = new Dictionary<string, Product>(StringComparer.Ordinal);
        foreach (var node in products.AsArray())
        {
            var product = new Product(
                (string)node!["id"]!,
                (string)node["sku"]!,
                (decimal)node["price"]!,
                (string)node["name"]!["ar"]!,
                (string)node["name"]!["en"]!);
            byId[product.Id] = product;
        }

        return new Catalogue(products, byId, Halalas((decimal)root["shipping"]!));
    }

    /// <summary>Prices a basket from product ids and quantities only; the browser never sends a price.</summary>
    public bool TryPrice(JsonElement items, out Basket basket, out string error)
    {
        basket = new Basket(Array.Empty<BasketLine>(), 0m, 0m);
        error = string.Empty;
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
        {
            error = "basket is empty";
            return false;
        }

        var lines = new List<BasketLine>();
        long subtotal = 0;
        foreach (var line in items.EnumerateArray())
        {
            var productId = line.ValueKind == JsonValueKind.Object && line.TryGetProperty("productId", out var id) && id.ValueKind == JsonValueKind.String
                ? id.GetString()
                : null;
            if (productId is null || !_byId.TryGetValue(productId, out var product))
            {
                error = $"unknown product {productId}";
                return false;
            }

            if (!line.TryGetProperty("quantity", out var q)
                || q.ValueKind != JsonValueKind.Number
                || !q.TryGetDecimal(out var quantity)
                || quantity != decimal.Truncate(quantity)
                || quantity < 1
                || quantity > 10)
            {
                error = "quantity must be 1–10";
                return false;
            }

            var lineTotal = Halalas(product.Price) * (long)quantity;
            subtotal += lineTotal;
            lines.Add(new BasketLine(product, (int)quantity, Riyals(lineTotal)));
        }

        basket = new Basket(lines, Riyals(_shippingHalalas), Riyals(subtotal + _shippingHalalas));
        return true;
    }

    private static long Halalas(decimal riyals) => (long)Math.Round(riyals * 100m, MidpointRounding.AwayFromZero);

    private static decimal Riyals(long halalas) => halalas / 100m;
}
