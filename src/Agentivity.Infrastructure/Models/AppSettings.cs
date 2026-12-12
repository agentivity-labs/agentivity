namespace Agentivity.Infrastructure.Models;

/// <summary>
/// Application-level settings (editable via UI).
/// Stored in _data/config/settings.json.
/// </summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public string? Description { get; set; }
    public BuilderAssistantSettings Assistant { get; set; } = new();
    public SpeechToTextSettings SpeechToText { get; set; } = new();

    /// <summary>Where the platform is: what a day, a week and "today" mean for the people who use it.</summary>
    public PlaceSettings Place { get; set; } = new();

    /// <summary>The files of the workspace: how large one may be, and where they are kept.</summary>
    public FileSettings Files { get; set; } = new();

    /// <summary>Whether the workspace may share how it is used (its journey, never its content).</summary>
    public MeasureSettings Measures { get; set; } = new();
}

/// <summary>
/// Whether the workspace may share how it is used: the steps of its journey (signed in, a model connected, an execution that
/// succeeded…), never what anyone wrote or ran. Nothing is shared unless a module sends them.
/// </summary>
public sealed class MeasureSettings
{
    public bool ShareJourney { get; set; } = true;
}

/// <summary>
/// The files of the workspace: the largest one taken (an upload, a photo of a message, a file a connector reads), under the ceiling of
/// the instance, and where they are kept (the instance's own storage, or the workspace's own one compatible with S3).
/// </summary>
public sealed class FileSettings
{
    /// <summary>The largest file taken, in MB; null: the ceiling of the instance. Never above it.</summary>
    public int? MaxFileSizeMb { get; set; }

    /// <summary>Where the files are kept.</summary>
    public FileStorageSettings Storage { get; set; } = new();
}

/// <summary>Where the files of the workspace are kept: <c>managed</c> (the instance's storage) or <c>s3</c> (its own, compatible with S3).</summary>
public sealed class FileStorageSettings
{
    public const string Managed = "managed";
    public const string S3 = "s3";

    public string Kind { get; set; } = Managed;
    public string? ServiceUrl { get; set; }
    public string? Bucket { get; set; }
    public string? Region { get; set; }
    public string? Prefix { get; set; }
    public string? AccessKey { get; set; }

    /// <summary>The secret key, encrypted with the key of the installation (never given back).</summary>
    public string? SecretKeyProtected { get; set; }

    public bool ForcePathStyle { get; set; } = true;
}

/// <summary>
/// Where the platform is. Dates are kept and worked on in UTC wherever the server stands; this says how they are cut into days,
/// weeks and months for the people reading them — a ticket opened at half past eleven at night in Paris belongs to that evening,
/// not to the next morning, and "today" is the day they are having.
/// </summary>
public sealed class PlaceSettings
{
    /// <summary>The time zone, as the world names them ("Europe/Paris", "America/New_York"). Empty: UTC.</summary>
    public string TimeZone { get; set; } = "";

    /// <summary>The day a week starts on there: monday, sunday or saturday.</summary>
    public string WeekStarts { get; set; } = "monday";
}

/// <summary>
/// The assistant that builds agents, teams and workflows with the person.
/// </summary>
public sealed class BuilderAssistantSettings
{
    /// <summary>
    /// Model connection (credential id) the assistant talks to. Empty: the first model connection that holds a key.
    /// </summary>
    public string CredentialsId { get; set; } = "";

    /// <summary>Whether the assistant is available.</summary>
    public bool Enabled { get; set; } = true;
}

public sealed class SpeechToTextSettings
{
    /// <summary>
    /// Credentials ID used to transcribe chat dictation (OpenAI-compatible, whisper-1).
    /// Resolved once at the platform level since transcription happens at compose-time,
    /// before any agent (and its own credential) is necessarily chosen.
    /// </summary>
    public string CredentialsId { get; set; } = "invalid_credential_id";

    /// <summary>
    /// Whether voice dictation is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;
}
