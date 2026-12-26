using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace KyrolusSous.OpenApi.SwaggerUI;

/// <summary>
/// Documentation UI provider that maps Swagger UI via Swashbuckle.
/// </summary>
public sealed class KyrolusSwaggerUiProvider : IKyrolusOpenApiUiProvider
{
    private readonly Action<SwaggerUIOptions>? _configureSwaggerUi;

    public KyrolusSwaggerUiProvider() : this(null)
    {
    }

    public KyrolusSwaggerUiProvider(Action<SwaggerUIOptions>? configureSwaggerUi)
    {
        _configureSwaggerUi = configureSwaggerUi;
    }

    /// <inheritdoc />
    public string ProviderName => "SwaggerUI";

    /// <inheritdoc />
    public void MapUi(WebApplication app, KyrolusOpenApiOptions options, IReadOnlyList<KyrolusApiVersionInfo> versions)
    {
        if (!options.EnableSwaggerUi || versions.Count == 0)
        {
            return;
        }

        var routePrefix = string.IsNullOrWhiteSpace(options.SwaggerUiRoutePrefix)
            ? "swagger"
            : options.SwaggerUiRoutePrefix.Trim('/');

        if (OpenApiServiceExtensions.ShouldRequireAuthorization(app, options))
        {
            var policy = options.OpenApiAuthorizationPolicy;
            app.UseWhen(
                context => context.Request.Path.StartsWithSegments($"/{routePrefix}", StringComparison.OrdinalIgnoreCase),
                branch =>
                {
                    branch.Use(async (context, next) =>
                    {
                        if (context.User.Identity?.IsAuthenticated != true)
                        {
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return;
                        }

                        if (!string.IsNullOrWhiteSpace(policy))
                        {
                            var authorizationService = context.RequestServices.GetService<IAuthorizationService>();
                            if (authorizationService is null)
                            {
                                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                                return;
                            }

                            var result = await authorizationService.AuthorizeAsync(context.User, resource: null, policy);
                            if (!result.Succeeded)
                            {
                                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                                return;
                            }
                        }

                        await next(context);
                    });
                    ConfigureSwaggerUi(branch, options, versions, routePrefix);
                });
            return;
        }

        ConfigureSwaggerUi(app, options, versions, routePrefix);
    }

    private void ConfigureSwaggerUi(
        IApplicationBuilder app,
        KyrolusOpenApiOptions options,
        IReadOnlyList<KyrolusApiVersionInfo> versions,
        string routePrefix)
    {
        app.UseSwaggerUI(swaggerUiOptions =>
        {
            swaggerUiOptions.RoutePrefix = routePrefix;
            swaggerUiOptions.DocumentTitle = options.UiDocumentTitle ?? versions[0].Title;

            foreach (var version in versions)
            {
                var endpointName = version.Title.Contains(version.Version, StringComparison.OrdinalIgnoreCase)
                    ? version.Title
                    : $"{version.Title} {version.Version}";

                swaggerUiOptions.SwaggerEndpoint($"/openapi/{version.Version}.json", endpointName);
            }

            if (!string.IsNullOrWhiteSpace(options.CustomCss))
            {
                swaggerUiOptions.InjectStylesheet(options.CustomCss);
            }

            if (!string.IsNullOrWhiteSpace(options.FaviconUrl) && IsSafeFaviconUrl(options.FaviconUrl))
            {
                var encodedFaviconUrl = System.Net.WebUtility.HtmlEncode(options.FaviconUrl.Trim());
                swaggerUiOptions.HeadContent += $"<link rel=\"icon\" href=\"{encodedFaviconUrl}\" />";
            }

            _configureSwaggerUi?.Invoke(swaggerUiOptions);
        });
    }

    private static bool IsSafeFaviconUrl(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.StartsWith('/') && !trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
               && (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                   || uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));
    }
}
