namespace ValorantPorting.Infrastructure;

public static class ProductInfo
{
    /// <summary>Version of this build (the VERSION file), as sent in the User-Agent of web requests.</summary>
    public static readonly string? Version = typeof(ProductInfo).Assembly.GetName().Version?.ToString(3);
}
