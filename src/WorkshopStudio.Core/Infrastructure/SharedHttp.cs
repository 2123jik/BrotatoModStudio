namespace WorkshopStudio.Core.Infrastructure;

/// <summary>
/// Centralized HttpClient pool to avoid socket exhaustion from ad-hoc new HttpClient() calls.
/// </summary>
public static class SharedHttp
{
    public static HttpClient Quick { get; } = CreateClient(TimeSpan.FromSeconds(15));
    public static HttpClient Default { get; } = CreateClient(TimeSpan.FromSeconds(45));
    public static HttpClient Download { get; } = CreateClient(TimeSpan.FromMinutes(5));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WorkshopStudio/1.0");
        return client;
    }
}