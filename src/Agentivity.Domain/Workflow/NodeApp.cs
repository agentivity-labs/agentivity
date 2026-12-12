namespace Agentivity.Domain.Workflow;

/// <summary>What a node is for an application: its step, what gives an agent the application, or a channel to its people.</summary>
public enum NodeAppRole
{
    /// <summary>A step of a workflow that calls the application (Slack, HubSpot…), with no model.</summary>
    Step,

    /// <summary>Gives an agent the application: one tool per operation allowed on the node.</summary>
    AgentTool,

    /// <summary>Connects an agent or an interaction step to the people of the application: it asks there and takes their reply, and can give the agent its operations.</summary>
    Channel,
}

/// <summary>One thing the application can do through the node.</summary>
/// <param name="Key">The value stored by the node: <c>resource.operation</c> (<c>message.send</c>).</param>
/// <param name="Reads">True when it only reads; false when it changes something in the application.</param>
/// <param name="ForAgents">False for what only a step can do (pausing the run, say).</param>
/// <param name="Switch">
/// The input of the node that allows it for an agent, when it is not <c>allow_</c> followed by the key with an underscore for the
/// dot (<c>allow_message_send</c>): the E-mail channel allows reading, sending and filing as three switches.
/// </param>
public sealed record NodeAppOperation(string Key, string Label, string Description, bool Reads, bool ForAgents = true, string? Switch = null)
{
    /// <summary>The input that allows it for an agent.</summary>
    public string SwitchInput => Switch ?? "allow_" + Key.Replace('.', '_');
}

/// <summary>What the application can start an agent, a team or a workflow with.</summary>
/// <param name="Key">The trigger's id in the application (<c>message.received</c>).</param>
public sealed record NodeAppTrigger(string Key, string Label, string Description);

/// <summary>
/// The application a node belongs to and what it is for it. Declared by the node, so that what the platform offers can be read
/// by application and by role, and never guessed from a type's name.
/// </summary>
/// <param name="Id">The application's id, the same for all its nodes (<c>slack</c>, <c>google_sheets</c>).</param>
/// <param name="Name">The application's name as people write it (<c>Slack</c>, <c>Google Sheets</c>).</param>
public sealed record NodeApp(string Id, string Name, NodeAppRole Role, IReadOnlyList<NodeAppOperation> Operations, IReadOnlyList<NodeAppTrigger> Triggers)
{
    public NodeApp(string id, string name, NodeAppRole role)
        : this(id, name, role, [], []) { }
}
