using System.Globalization;
using KyrolusSous.Localization.Abstractions;
using KyrolusSous.Localization.Json;
using Shouldly;
using Xunit;

namespace KyrolusSous.Localization.UnitTests;

public sealed class LocalizationSecurityAuditRegressionTests
{
    [Fact(DisplayName = "DictionaryLocalizer does not format missing keys with arguments")]
    public void DictionaryLocalizer_MissingKey_DoesNotInterpolateArguments()
    {
        var localizer = new KyrolusDictionaryLocalizer(
            new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["hello"] = "Hello {name}"
                }
            });

        var result = localizer.GetString("missing {secret}", new Dictionary<string, object?> { ["secret"] = "TOP_SECRET" }, CultureInfo.GetCultureInfo("en"));
        result.ResourceNotFound.ShouldBeTrue();
        result.Value.ShouldBe("missing {secret}");
    }

    [Fact(DisplayName = "JsonLocalizer does not format missing keys with arguments")]
    public void JsonLocalizer_MissingKey_DoesNotInterpolateArguments()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"kyrolus-loc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "en.json"), "{\"hello\":\"Hello {name}\"}");
            using var localizer = new KyrolusJsonLocalizer(new KyrolusJsonLocalizationOptions { DirectoryPath = dir });

            var result = localizer.GetString("missing {secret}", new Dictionary<string, object?> { ["secret"] = "TOP_SECRET" }, CultureInfo.GetCultureInfo("en"));
            result.ResourceNotFound.ShouldBeTrue();
            result.Value.ShouldBe("missing {secret}");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact(DisplayName = "LocalizationFormatter handles repeated open braces linearly without breaking valid placeholders")]
    public void LocalizationFormatter_RepeatedOpenBraces_LinearAndPreservesValidPlaceholder()
    {
        var template = new string('{', 20_000) + "{name}" + "}";
        var formatted = KyrolusLocalizationFormatter.Format(template, new Dictionary<string, object?> { ["name"] = "Kyrolus" });
        formatted.ShouldEndWith("Kyrolus}");
        formatted.StartsWith(new string('{', 20_000), StringComparison.Ordinal).ShouldBeTrue();
    }
}
