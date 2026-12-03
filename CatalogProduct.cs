using System.Text.Json;
using System.Text.RegularExpressions;

namespace CtrlSSaveAssistant;

internal sealed record CatalogProduct(string Id, string Name, string Category, string[] Images,
    string[] Aliases, string[] Hints, string Website);

internal static class ProductLibrary
{
    internal const string Custom = "自定义程序";
    internal static readonly IReadOnlyList<CatalogProduct> All = Load();
    private static readonly Dictionary<string, CatalogProduct> ById = All.ToDictionary(product => product.Id);
    private static readonly Dictionary<string, CatalogProduct> ExactImages = All
        .SelectMany(product => product.Images.Where(image => !image.Contains('#')).Select(image => (image, product)))
        .ToDictionary(item => item.image, item => item.product, StringComparer.OrdinalIgnoreCase);
    private static readonly (string Prefix, Regex Pattern, CatalogProduct Product)[] NumberedImages = All
        .SelectMany(product => product.Images.Where(image => image.Contains('#')).Select(image =>
            (image[..image.IndexOf('#')], new Regex("^" + string.Join(@"(?:[ _-]?[0-9]+(?:[._-][0-9]+)*)?",
                image.Split('#').Select(Regex.Escape)) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                product))).ToArray();

    private static CatalogProduct[] Load()
    {
        using var stream = typeof(ProductLibrary).Assembly.GetManifestResourceStream("catalog.products.json")
            ?? throw new InvalidDataException("缺少软件目录。");
        return JsonSerializer.Deserialize<CatalogProduct[]>(stream) ?? throw new InvalidDataException("软件目录为空。");
    }

    internal static CatalogProduct? Get(string? id) => id is null ? null : ById.GetValueOrDefault(id);

    internal static CatalogProduct? ByImage(string image)
    {
        if (ExactImages.TryGetValue(image, out var product))
            return product;
        foreach (var item in NumberedImages)
            if (image.StartsWith(item.Prefix, StringComparison.OrdinalIgnoreCase) && item.Pattern.IsMatch(image))
                return item.Product;
        return null;
    }
}
