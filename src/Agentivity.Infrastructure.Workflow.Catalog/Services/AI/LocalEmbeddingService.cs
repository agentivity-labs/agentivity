using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Hosting;
using Agentivity.Infrastructure.Core.Llm.Knowledge;
using Agentivity.Infrastructure.Options;
using Agentivity.Infrastructure.Workflow.Catalog.AI.Models;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Models.Capabilities;
using Agentivity.Infrastructure.Workflows.Resources;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.AI;

/// <summary>
/// Shared local ONNX embedding model (all-MiniLM-L6-v2) — loaded once, in the background once the platform listens (see
/// <see cref="LocalEmbeddingWarmUp"/>), and reused by both
/// <c>EmbeddingsLocalNode</c> (the graph-visible resource node) and every memory/vector-store
/// node's zero-configuration default when no other embedding is bundled or connected. A DI
/// singleton (not a <c>Node</c> itself) specifically so ordinary nodes can constructor-inject it —
/// <c>Node</c> subtypes are only registered under the open <c>Node</c> service type (see
/// <c>CatalogPlugin.ConfigureServices</c> / <c>ServiceCollectionExtensions.AddSingleton(typeof(Node), nodeType)</c>),
/// so a concrete node type can never be resolved as itself.
/// <para>
/// The model is the one an image carries (<c>_llmmodels</c> beside the application, in an image), else the one downloaded
/// into the models folder. Building the service loads nothing: the node factory builds it at start, and loading the model there
/// held the server seconds before it listened. What needs the model waits for the one load.
/// </para>
/// </summary>
public sealed class LocalEmbeddingService : IEmbeddingProvider, ITextEmbedder, IDisposable
{
    /// <summary>The folder, beside the application, where an image carries the models it ships with.</summary>
    public const string BundledFolder = "_llmmodels";

    private const string ModelName = "all-MiniLM-L6-v2";

    private readonly Lazy<Task<OnnxLocalEmbeddingCapability?>> _onnx;

    /// <summary>False until the model is loaded, and when it could not be found or downloaded. <see cref="EnsureLoadedAsync"/> waits for the load.</summary>
    public bool IsAvailable => Loaded is not null;

    public LocalEmbeddingService(IOptions<LLMModelsOptions> modelsOptions, ILogger<LocalEmbeddingService> logger)
        : this(modelsOptions, logger, network: null) { }

    /// <summary>[network] stands for the internet in tests: the download goes through it. [bundledModelsPath] is where an image carries its models.</summary>
    internal LocalEmbeddingService(IOptions<LLMModelsOptions> modelsOptions, ILogger<LocalEmbeddingService> logger, HttpMessageHandler? network, string? bundledModelsPath = null)
    {
        ArgumentNullException.ThrowIfNull(modelsOptions);
        ArgumentNullException.ThrowIfNull(logger);

        string modelsBasePath = PathResolver.Resolve(modelsOptions.Value.StoragePath);
        string bundled = bundledModelsPath ?? Path.Combine(AppContext.BaseDirectory, BundledFolder);
        _onnx = new(() => LoadHeldAsync(bundled, modelsBasePath, logger, network));
    }

    /// <summary>Test-only constructor — skips the model lookup/download entirely so unit tests
    /// that exercise a node's bundled-credentials or external-port path (never the local fallback
    /// itself) don't need a real ONNX model file or network access just to construct the node.</summary>
    public LocalEmbeddingService(OnnxLocalEmbeddingCapability? onnx)
    {
        _onnx = new(() => Task.FromResult(onnx));
    }

    /// <summary>Starts loading the model, without waiting for it.</summary>
    public void WarmUp() => _ = _onnx.Value;

    /// <summary>Waits for the model; false when it could not be found or downloaded.</summary>
    public async Task<bool> EnsureLoadedAsync(CancellationToken cancellationToken = default) => await _onnx.Value.WaitAsync(cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Where the model file is under a folder of models (the one an image carries, or the one it is downloaded to).</summary>
    internal static string ModelFile(string modelsPath) => Path.Combine(modelsPath, "sentence-transformers", ModelName, "model.onnx");

    // Held like any work of its own, off the caller's thread: a workspace does not stop in the middle of a download.
    private static async Task<OnnxLocalEmbeddingCapability?> LoadHeldAsync(string bundledModelsPath, string modelsBasePath, ILogger logger, HttpMessageHandler? network)
    {
        OnnxLocalEmbeddingCapability? onnx = null;
        await InactivityCoordinator.Current.Run("models.embeddings", async () => onnx = await LoadAsync(bundledModelsPath, modelsBasePath, logger, network).ConfigureAwait(false)).ConfigureAwait(false);
        return onnx;
    }

    private static async Task<OnnxLocalEmbeddingCapability?> LoadAsync(string bundledModelsPath, string modelsBasePath, ILogger logger, HttpMessageHandler? network)
    {
        string onnxModelPath = ModelFile(bundledModelsPath);
        if (!File.Exists(onnxModelPath))
        {
            onnxModelPath = ModelFile(modelsBasePath);
            if (!File.Exists(onnxModelPath))
            {
                logger.LogInformation("ONNX model not found, attempting download from HuggingFace...");
                string? why = await OnnxModelDownloader.DownloadSentenceTransformerAsync(ModelName, modelsBasePath, logger, network).ConfigureAwait(false);

                if (why is not null)
                    logger.LogWarning("The free local embedding model could not be downloaded: {Why}. Everything else works; what uses this model (Knowledge Bases, Local Embeddings, a vector store with no Embeddings connected) will say so when it runs. The download is tried again at the next start.", why);
            }
        }

        if (!File.Exists(onnxModelPath))
            return null;

        var onnx = new OnnxLocalEmbeddingCapability(onnxModelPath, logger);
        logger.LogInformation("Local ONNX embedding model loaded (100% offline).");
        return onnx;
    }

    public async Task<float[]> CreateEmbeddingAsync(ResourceBinding binding, string text, CancellationToken cancellationToken = default) =>
        await (await LoadedAsync(cancellationToken).ConfigureAwait(false)).CreateEmbeddingAsync(text, cancellationToken).ConfigureAwait(false);

    public async Task<List<float[]>> CreateBatchEmbeddingsAsync(ResourceBinding binding, IEnumerable<string> texts, CancellationToken cancellationToken = default) =>
        await (await LoadedAsync(cancellationToken).ConfigureAwait(false)).CreateBatchEmbeddingsAsync(texts, cancellationToken).ConfigureAwait(false);

    /// <summary>The vectors of the Knowledge Bases: the same free local model.</summary>
    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
        await (await LoadedAsync(cancellationToken).ConfigureAwait(false)).CreateBatchEmbeddingsAsync(texts, cancellationToken).ConfigureAwait(false);

    public int GetEmbeddingDimensions(ResourceBinding binding) => Loaded?.EmbeddingDimensions ?? 384;

    public string GetModelName(ResourceBinding binding) => Loaded?.ModelName ?? "all-MiniLM-L6-v2 (ONNX Local)";

    private OnnxLocalEmbeddingCapability? Loaded => _onnx.IsValueCreated && _onnx.Value.IsCompletedSuccessfully ? _onnx.Value.Result : null;

    private async Task<OnnxLocalEmbeddingCapability> LoadedAsync(CancellationToken cancellationToken) =>
        await _onnx.Value.WaitAsync(cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The free local embedding model is not available: it could not be downloaded when the platform started (the log says why). Connect an Embeddings node to the memory, or restart the platform once it can reach huggingface.co.");

    public void Dispose() => Loaded?.Dispose();
}

/// <summary>Loads the local embedding model once the platform listens, so a Knowledge Base does not wait for it at its first search.</summary>
public sealed class LocalEmbeddingWarmUp(LocalEmbeddingService embeddings, IHostApplicationLifetime lifetime) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = lifetime.ApplicationStarted.Register(embeddings.WarmUp);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
