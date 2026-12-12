using Agentivity.Domain.Credentials;

namespace Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;

/// <summary>The models a module offers with a model connection (a list chosen for it), or null to keep what the provider says.</summary>
public interface ILlmModelOffer
{
    IReadOnlyList<string>? ModelsOf(string templateId);
}
