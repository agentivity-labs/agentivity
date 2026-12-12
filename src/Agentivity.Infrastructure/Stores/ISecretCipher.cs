namespace Agentivity.Infrastructure.Stores;

/// <summary>
/// Encrypts a secret that is not a connection's (what a service gave a trigger when it was registered) with the installation's key,
/// the one of the connections (<see cref="CredentialsSecrets"/>), so that it is never kept in clear.
/// </summary>
public interface ISecretCipher
{
    Task<string> ProtectAsync(string plain, CancellationToken cancellationToken = default);

    /// <summary>The secret in clear; null when the installation's key cannot read it.</summary>
    Task<string?> UnprotectAsync(string stored, CancellationToken cancellationToken = default);
}
