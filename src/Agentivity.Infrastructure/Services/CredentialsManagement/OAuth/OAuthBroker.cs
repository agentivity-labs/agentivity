namespace Agentivity.Infrastructure.Workflow.Services.CredentialsManagement.OAuth;

/// <summary>
/// An app of a provider that a module offers, whose secret the instance never has: it gives the app's public id when a sign-in
/// starts, and exchanges each code and renewal itself.
/// </summary>
public interface IOAuthBroker
{
    /// <summary>The app for <paramref name="provider"/>; null when it has none. Throws an <see cref="OAuthException"/> when it cannot be reached.</summary>
    Task<OAuthBrokerClient?> ClientAsync(OAuthProvider provider, CancellationToken cancellationToken);

    /// <summary>Exchanges a code or renews a token (<paramref name="form"/>, without the return address): the provider's answer as it is.</summary>
    Task<HttpResponseMessage> TokenAsync(OAuthProvider provider, IReadOnlyDictionary<string, string> form, CancellationToken cancellationToken);
}

/// <summary>The app of a broker: its public id, the address the provider sends the person back to, and how the state starts.</summary>
public sealed record OAuthBrokerClient(string ClientId, string RedirectUri, string StatePrefix = "");

/// <summary>The <see cref="IOAuthBroker"/> of the instance, set by the module that offers one when the instance starts.</summary>
public static class OAuthBrokers
{
    public static IOAuthBroker? Current { get; private set; }

    public static void Use(IOAuthBroker? broker) => Current = broker;
}
