using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Blobs.Http.Tests;

public sealed class BlobHttpOptionsTests
{
    private static ServiceProvider Build(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddBazaarBlobHttp(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void The_defaults_are_valid()
    {
        Assert.True(new BlobHttpOptionsValidator().Validate(null, new BlobHttpOptions()).Succeeded);
    }

    [Fact]
    public void Blob_settings_bind_from_the_http_section()
    {
        using var provider = Build(new Dictionary<string, string?> { ["Bazaar:Http:MaxBlobBytes"] = "1000", ["Bazaar:Http:MaxChunkBytes"] = "100", ["Bazaar:Http:UploadTtlHours"] = "3" });
        var options = provider.GetRequiredService<BlobHttpOptions>();
        Assert.Equal(1000, options.MaxBlobBytes);
        Assert.Equal(100, options.MaxChunkBytes);
        Assert.Equal(3, options.UploadTtlHours);
    }

    [Theory]
    [InlineData("Bazaar:Http:MaxBlobBytes", "0")]
    [InlineData("Bazaar:Http:MaxBlobBytes", "1073741825")]
    [InlineData("Bazaar:Http:MaxChunkBytes", "0")]
    [InlineData("Bazaar:Http:MaxChunkBytes", "16777217")]
    [InlineData("Bazaar:Http:MaxActiveUploadsPerPrincipal", "0")]
    [InlineData("Bazaar:Http:UploadTtlHours", "0")]
    public void Out_of_range_blob_settings_fail_validation(string key, string value)
    {
        using var provider = Build(new Dictionary<string, string?> { [key] = value });
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<BlobHttpOptions>>().Value);
    }

    [Fact]
    public void The_validator_names_each_failing_setting()
    {
        var result = new BlobHttpOptionsValidator().Validate(null, new BlobHttpOptions { MaxBlobBytes = BlobHttpOptions.BlobCeilingBytes + 1, MaxChunkBytes = 0 });
        Assert.False(result.Succeeded);
        Assert.Contains("MaxBlobBytes must be between 1 and 1 GiB.", result.Failures!);
        Assert.Contains("MaxChunkBytes must be between 1 and 16 MiB.", result.Failures!);
    }
}
