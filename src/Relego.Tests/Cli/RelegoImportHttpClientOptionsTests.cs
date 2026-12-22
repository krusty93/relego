using Microsoft.Extensions.Configuration;
using Relego.Cli.Infrastructure;

namespace Relego.Tests.Cli;

public sealed class RelegoImportHttpClientOptionsTests
{
    [Fact]
    public void GetUploadTimeout_WhenUnset_UsesLongerDefault()
    {
        var configuration = new ConfigurationBuilder().Build();

        Assert.Equal(TimeSpan.FromSeconds(300), RelegoImportHttpClientOptions.GetUploadTimeout(configuration));
    }

    [Fact]
    public void GetUploadTimeout_WhenConfigured_UsesSeconds()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [RelegoImportHttpClientOptions.UploadTimeoutSecondsKey] = "90"
            })
            .Build();

        Assert.Equal(TimeSpan.FromSeconds(90), RelegoImportHttpClientOptions.GetUploadTimeout(configuration));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    public void GetUploadTimeout_WhenInvalid_Throws(string configured)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [RelegoImportHttpClientOptions.UploadTimeoutSecondsKey] = configured
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() => RelegoImportHttpClientOptions.GetUploadTimeout(configuration));
    }
}
