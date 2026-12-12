using System.Text.Json;

namespace Agentivity.Domain.Arguments;

/// <summary>
/// UI rendering hints for any named, typed input parameter.
/// </summary>
public sealed class ArgumentUiMetadata
{
    public bool? Multiline { get; init; }
    public int? Rows { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public string? Placeholder { get; init; }
    public string? Format { get; init; }
    public string? Tab { get; init; }
    public string? Group { get; init; }
    public int? Order { get; init; }
    public string? Editor { get; init; }
    public JsonElement? StructuredEditorDefinition { get; init; }

    /// <summary>
    /// For an <see cref="ArgumentType.AssetRef"/> input: the kind of workspace asset it references
    /// by id (e.g. <c>"datatable"</c>). The Studio shows a picker over that kind of asset — its
    /// name, never its raw id — instead of a plain text field; the stored value stays the id.
    /// </summary>
    public string? AssetKind { get; init; }

    /// <summary>
    /// Shown only while every named input holds one of the listed values. Static, read by the Studio without a server call;
    /// what a hidden input holds stays stored and is ignored by the node.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? ShowWhen { get; init; }

    /// <summary>Required only while every named input holds one of the listed values. Same shape as <see cref="ShowWhen"/>; the node checks it when it runs.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? RequiredWhen { get; init; }

    /// <summary>For a choice whose values start with the value of another choice and a dot: only those are offered, and it follows when the other changes.</summary>
    public string? ChoicesFollow { get; init; }

    /// <summary>What each value of a choice does, said under the field and read by the Assistant.</summary>
    public IReadOnlyDictionary<string, string>? ChoiceNotes { get; init; }

    /// <summary>The live list offered for this text input, as <c>connector/list</c>. A value can still be typed or bound.</summary>
    public string? LiveList { get; init; }

    /// <summary>The input holding the connection the live list is read with.</summary>
    public string? LiveListCredentials { get; init; }

    /// <summary>The input whose value the live list depends on, when it does.</summary>
    public string? LiveListDependsOn { get; init; }
}
