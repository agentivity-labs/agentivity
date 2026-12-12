namespace Agentivity.Infrastructure.Core.Llm.Usage;

/// <summary>
/// Where the table <c>llm_usage</c> is kept, for a reader that runs outside this process: the engine
/// (<see cref="Sqlite"/> or <see cref="Postgres"/>) and how to reach it (the path of the file, or the connection string). The workspace
/// module that keeps the calls says it; none says it when they are not kept in a database.
/// </summary>
public sealed record LlmUsageDatabase(string Engine, string Connection)
{
    public const string Sqlite = "sqlite";
    public const string Postgres = "postgres";
}
