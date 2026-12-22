using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Relego.Cli.Infrastructure;

public static class RelegoImportHttpClientOptions
{
    public const string UploadTimeoutSecondsKey = "RELEGO_IMPORT_UPLOAD_TIMEOUT_SECONDS";
    public const int DefaultUploadTimeoutSeconds = 300;
    private const int MaximumUploadTimeoutSeconds = int.MaxValue / 1000;

    public static TimeSpan GetUploadTimeout(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var configured = configuration[UploadTimeoutSecondsKey];
        if (string.IsNullOrWhiteSpace(configured))
        {
            return TimeSpan.FromSeconds(DefaultUploadTimeoutSeconds);
        }

        if (!int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds <= 0
            || seconds > MaximumUploadTimeoutSeconds)
        {
            throw new InvalidOperationException(
                $"{UploadTimeoutSecondsKey} must be a positive whole number no greater than {MaximumUploadTimeoutSeconds}.");
        }

        return TimeSpan.FromSeconds(seconds);
    }
}
