namespace Agentivity.Infrastructure.Web;

/// <summary>
/// The HTTP client for a service that takes its secret in the address (Telegram's bot&lt;token&gt;/): the factory's request logs
/// write the address, so this client writes none.
/// </summary>
public static class UnloggedHttpClient
{
    public const string Name = "agentivity-unlogged";
}
