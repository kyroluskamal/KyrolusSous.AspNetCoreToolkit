using KyrolusSous.Validation.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;

namespace KyrolusSous.Validation.Runtime.UnitTests;

public sealed class KyrolusAsyncOptionsValidationTests
{
    private sealed class SampleAsyncOptions
    {
        public string Endpoint { get; set; } = string.Empty;
    }

    private sealed class SampleAsyncOptionsValidator : IAsyncValidateOptions<SampleAsyncOptions>
    {
        public ValidateOptionsResult Validate(string? name, SampleAsyncOptions options)
            => Uri.TryCreate(options.Endpoint, UriKind.Absolute, out _)
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Endpoint must be a valid absolute URI.");

        public async Task<ValidateOptionsResult> ValidateAsync(string? name, SampleAsyncOptions options, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return Uri.TryCreate(options.Endpoint, UriKind.Absolute, out _)
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Endpoint must be a valid absolute URI.");
        }
    }

    [Fact(DisplayName = "AddKyrolusAsyncOptionsValidation: Passes when async validator succeeds")]
    public async Task ValidateAllKyrolusOptionsAsync_Succeeds_WhenValid()
    {
        var services = new ServiceCollection();
        services.Configure<SampleAsyncOptions>(o => o.Endpoint = "https://api.kyrolus.dev");
        services.AddKyrolusAsyncOptionsValidation<SampleAsyncOptions, SampleAsyncOptionsValidator>();

        using var provider = services.BuildServiceProvider();
        await provider.ValidateAllKyrolusOptionsAsync();
    }

    [Fact(DisplayName = "AddKyrolusAsyncOptionsValidation: Throws OptionsValidationException when async validator fails")]
    public async Task ValidateAllKyrolusOptionsAsync_Throws_WhenInvalid()
    {
        var services = new ServiceCollection();
        services.Configure<SampleAsyncOptions>(o => o.Endpoint = "not-a-uri");
        services.AddKyrolusAsyncOptionsValidation<SampleAsyncOptions, SampleAsyncOptionsValidator>();

        using var provider = services.BuildServiceProvider();
        var ex = await Should.ThrowAsync<OptionsValidationException>(() => provider.ValidateAllKyrolusOptionsAsync());
        ex.Failures.ShouldContain("Endpoint must be a valid absolute URI.");
    }
}
