namespace Agentivity.Infrastructure.Modules;

public sealed class ModuleRegistrationOptions
{
    public string StoragePath { get; set; } = "_modules/";
    public List<ModuleRegistration> Registrations { get; set; } = [];
}

public sealed class ModuleRegistration
{
    public string Type { get; set; } = string.Empty;
    public string? AssemblyPath { get; set; }
    public bool Enabled { get; set; } = true;

    /// <summary>The module is loaded only when this setting has a value (a workspace module of another database: its connection string).</summary>
    public string? WhenSet { get; set; }

    /// <summary>The module is loaded only when this setting has no value (the SQLite workspace: no connection string of another database).</summary>
    public string? UnlessSet { get; set; }

    /// <summary>Whether the module is loaded with <paramref name="configuration"/>: enabled, and its condition met.</summary>
    public bool AppliesTo(Microsoft.Extensions.Configuration.IConfiguration configuration) =>
        Enabled
        && (WhenSet is not { Length: > 0 } when || !string.IsNullOrWhiteSpace(configuration[when]))
        && (UnlessSet is not { Length: > 0 } unless || string.IsNullOrWhiteSpace(configuration[unless]));
}
