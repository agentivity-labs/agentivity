namespace Agentivity.Infrastructure.Storage.Files;

/// <summary>
/// The one file store every part of the instance holds (the files of the workspace, the caches of uploads, images and sounds): it
/// gives each call to the store in use, which may change while the instance runs. <see cref="Managed"/> is the store the instance
/// was set up with.
/// </summary>
public sealed class SwitchableFileStore(IFileStore managed) : IFileStore
{
    private IFileStore _current = managed ?? throw new ArgumentNullException(nameof(managed));

    /// <summary>The store the instance was set up with (<c>Files:Store</c>).</summary>
    public IFileStore Managed { get; } = managed;

    /// <summary>The store in use.</summary>
    public IFileStore Current => Volatile.Read(ref _current);

    /// <summary>Whether the store in use is another than the one the instance was set up with.</summary>
    public bool IsOwn => !ReferenceEquals(Current, Managed);

    /// <summary>From now on, every call goes to <paramref name="store"/>.</summary>
    public void Use(IFileStore store) => Volatile.Write(ref _current, store ?? throw new ArgumentNullException(nameof(store)));

    public string Kind => Current.Kind;

    public Task WriteAsync(string area, string name, Stream content, string? contentType = null, CancellationToken cancellationToken = default) => Current.WriteAsync(area, name, content, contentType, cancellationToken);

    public Task<Stream?> OpenReadAsync(string area, string name, CancellationToken cancellationToken = default) => Current.OpenReadAsync(area, name, cancellationToken);

    public Task<StoredFile?> FindAsync(string area, string name, CancellationToken cancellationToken = default) => Current.FindAsync(area, name, cancellationToken);

    public Task<IReadOnlyList<StoredFile>> ListAsync(string area, string? prefix = null, CancellationToken cancellationToken = default) => Current.ListAsync(area, prefix, cancellationToken);

    public Task<bool> DeleteAsync(string area, string name, CancellationToken cancellationToken = default) => Current.DeleteAsync(area, name, cancellationToken);

    public string? LocalPathOf(string area, string name) => Current.LocalPathOf(area, name);
}

/// <summary>
/// What the settings of the files say of where they are kept, as the Studio shows them, when a module offers another storage
/// than the instance's own. Without one, the files stay where the instance keeps them.
/// </summary>
public interface IFileStorageView
{
    /// <summary>Whether this workspace may choose another storage.</summary>
    bool Available { get; }

    /// <summary>The storage, as the settings say it (never a secret).</summary>
    object Describe(Agentivity.Infrastructure.Models.FileSettings files);
}

/// <summary>The settings of the files taken as the instance starts: the largest file the workspace takes.</summary>
public sealed class FileLimitAtStart(Agentivity.Infrastructure.Workflow.Services.AppSettingsService settings, Agentivity.Infrastructure.Workflow.Services.Media.UploadCacheService uploads, Microsoft.Extensions.Logging.ILogger<FileLimitAtStart> logger) : Microsoft.Extensions.Hosting.IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            uploads.UseMaxFileSizeMb((await settings.GetAsync(cancellationToken).ConfigureAwait(false)).Files.MaxFileSizeMb);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogError(logger, e, "The largest file of the workspace could not be read: {Message}", e.Message);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The folders of the files on disk, by area, as the media options name them.</summary>
public sealed record MediaFolders(IReadOnlyDictionary<string, string> ByArea);
