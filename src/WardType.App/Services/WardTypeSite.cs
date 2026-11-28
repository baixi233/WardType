using System.Reflection;

namespace WardType.App.Services;

internal static class WardTypeSite
{
    internal static Uri? ActivationRequestPage { get; } =
        ParseRequestUrl(typeof(WardTypeSite).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(metadata => metadata.Key == "ProRequestUrl")?.Value);

    internal static Uri? LocalesPage { get; } = GetLocalesPage(ActivationRequestPage);

    internal static Uri? GetLocalesPage(Uri? requestPage)
    {
        if (requestPage == null) return null;

        string origin = requestPage.GetLeftPart(UriPartial.Authority);
        return new Uri(origin + "/locales");
    }

    internal static Uri? ParseRequestUrl(string? configuredUrl) =>
        Uri.TryCreate(configuredUrl, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.Host.Length > 0 && url.UserInfo.Length == 0
            ? url
            : null;
}
