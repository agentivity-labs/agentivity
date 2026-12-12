using System.Collections;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Agentivity.Domain.Arguments;

/// <summary>
/// A value of the platform with its type: what every element (a step, an agent, a team, a workflow, a person, a tool, a channel)
/// gives another. The type is one of <see cref="ArgumentType"/>, and the value is always of the form that type says (an image is an
/// <see cref="ImageRef"/>, a file a <see cref="FileRef"/>, a number a <see cref="decimal"/>…): a value of another form is refused
/// when it is made, so two types are never mixed. Nothing here converts one type into another; that is done at the edges (what a
/// model is given, what a screen shows) or by a step made for it. Where the value is kept is another matter.
/// </summary>
[JsonConverter(typeof(TypedValueJsonConverter))]
public sealed class TypedValue
{
    private TypedValue(ArgumentType type, object value)
    {
        Type = type;
        Value = value;
    }

    public ArgumentType Type { get; }

    /// <summary>The value, of the form its <see cref="Type"/> says (see <see cref="FormOf"/>); never null.</summary>
    public object Value { get; }

    public static TypedValue Text(string text) => new(ArgumentType.Text, text ?? throw new ArgumentNullException(nameof(text)));

    public static TypedValue Number(decimal number) => new(ArgumentType.Number, number);

    public static TypedValue Number(long number) => new(ArgumentType.Number, (decimal)number);

    /// <summary>A number given as a <see cref="double"/>: kept exactly as it is written (0.1 stays 0.1); not a number, or an infinity, is refused.</summary>
    public static TypedValue Number(double number) =>
        double.IsFinite(number) && Math.Abs(number) < (double)decimal.MaxValue
            ? new(ArgumentType.Number, decimal.Parse(number.ToString("R", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture))
            : throw new TypedValueException($"{number} is not a number a value can hold.");

    public static TypedValue Boolean(bool value) => new(ArgumentType.Boolean, value);

    public static TypedValue Date(DateOnly day) => new(ArgumentType.Date, day);

    public static TypedValue DateTime(DateTimeOffset instant) => new(ArgumentType.DateTime, instant);

    /// <summary>The option chosen, by its value (a choice of several is a <see cref="TextList"/> of the options chosen).</summary>
    public static TypedValue Choice(string option) =>
        string.IsNullOrWhiteSpace(option) ? throw new TypedValueException("A choice names the option chosen: it cannot be empty.") : new(ArgumentType.Choice, option);

    public static TypedValue TextList(IEnumerable<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var list = texts.ToList();
        return list.Any(t => t is null) ? throw new TypedValueException("A list of texts holds texts only: one of them is missing.") : new(ArgumentType.TextList, (IReadOnlyList<string>)list.AsReadOnly());
    }

    public static TypedValue Image(ImageRef image) => new(ArgumentType.ImageRef, image ?? throw new ArgumentNullException(nameof(image)));

    public static TypedValue Images(WorkflowImagesRef images) => new(ArgumentType.ImagesRef, images ?? throw new ArgumentNullException(nameof(images)));

    public static TypedValue Images(IEnumerable<ImageRef> images) => Images(WorkflowImagesRef.FromImages(images ?? throw new ArgumentNullException(nameof(images))));

    public static TypedValue Audio(AudioRef audio) => new(ArgumentType.AudioRef, audio ?? throw new ArgumentNullException(nameof(audio)));

    public static TypedValue File(FileRef file) => new(ArgumentType.FileRef, file ?? throw new ArgumentNullException(nameof(file)));

    public static TypedValue Files(IEnumerable<FileRef> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var list = files.ToList();
        return list.Any(f => f is null) ? throw new TypedValueException("A list of files holds files only: one of them is missing.") : new(ArgumentType.FilesRef, (IReadOnlyList<FileRef>)list.AsReadOnly());
    }

    /// <summary>A structured value: a JSON object or a JSON array (a lone text, number or yes/no is a value of its own type). It is copied, so changing the node given changes nothing here.</summary>
    public static TypedValue Structured(JsonNode node) =>
        node is JsonObject or JsonArray ? new(ArgumentType.Structured, node.DeepClone()) : throw new TypedValueException("A structured value is a JSON object or a JSON array; a text, a number or a yes/no is a value of its own type.");

    public static TypedValue Asset(AssetReference asset) => new(ArgumentType.AssetRef, asset ?? throw new ArgumentNullException(nameof(asset)));

    public static TypedValue Credentials(CredentialsReference credentials) => new(ArgumentType.Credentials, credentials ?? throw new ArgumentNullException(nameof(credentials)));

    /// <summary>
    /// A value of <paramref name="type"/>, given in the form that type takes (see <see cref="FormOf"/>). A value of another form is
    /// refused, never turned into this type: an <see cref="ImageRef"/> is not a <see cref="FileRef"/>, a text "12" is not a number.
    /// </summary>
    public static TypedValue Of(ArgumentType type, object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return (type, value) switch
        {
            (ArgumentType.Text, string text) => Text(text),
            (ArgumentType.Number, decimal number) => Number(number),
            (ArgumentType.Number, int number) => Number(number),
            (ArgumentType.Number, long number) => Number(number),
            (ArgumentType.Number, double number) => Number(number),
            (ArgumentType.Boolean, bool flag) => Boolean(flag),
            (ArgumentType.Date, DateOnly day) => Date(day),
            (ArgumentType.DateTime, DateTimeOffset instant) => DateTime(instant),
            (ArgumentType.Choice, string option) => Choice(option),
            (ArgumentType.TextList, IEnumerable<string> texts) => TextList(texts),
            (ArgumentType.ImageRef, ImageRef image) => Image(image),
            (ArgumentType.ImagesRef, WorkflowImagesRef images) => Images(images),
            (ArgumentType.AudioRef, AudioRef audio) => Audio(audio),
            (ArgumentType.FileRef, FileRef file) => File(file),
            (ArgumentType.FilesRef, IEnumerable<FileRef> files) => Files(files),
            (ArgumentType.Structured, JsonNode node) => Structured(node),
            (ArgumentType.AssetRef, AssetReference asset) => Asset(asset),
            (ArgumentType.Credentials, CredentialsReference credentials) => Credentials(credentials),
            _ => throw new TypedValueException($"A value of type {ArgumentTypes.NameOf(type)} is {FormOf(type)}; {DescribeForm(value)} was given."),
        };
    }

    /// <summary>What a value of <paramref name="type"/> is, said plainly (for the messages that refuse another one).</summary>
    public static string FormOf(ArgumentType type) =>
        type switch
        {
            ArgumentType.Text => "a text",
            ArgumentType.Number => "a number",
            ArgumentType.Boolean => "a yes/no",
            ArgumentType.Date => "a day (DateOnly)",
            ArgumentType.DateTime => "an instant (DateTimeOffset)",
            ArgumentType.Choice => "the option chosen (a text)",
            ArgumentType.TextList => "a list of texts",
            ArgumentType.ImageRef => "an image (ImageRef)",
            ArgumentType.ImagesRef => "several images (ImagesRef)",
            ArgumentType.AudioRef => "a sound (AudioRef)",
            ArgumentType.FileRef => "a file (FileRef)",
            ArgumentType.FilesRef => "a list of files (FileRef)",
            ArgumentType.Structured => "a JSON object or array",
            ArgumentType.AssetRef => "an asset of the workspace (AssetReference)",
            ArgumentType.Credentials => "a connection (CredentialsReference)",
            _ => type.ToString(),
        };

    private static string DescribeForm(object value) =>
        value switch
        {
            string => "a text",
            bool => "a yes/no",
            decimal or int or long or double or float => "a number",
            ImageRef => FormOf(ArgumentType.ImageRef),
            WorkflowImagesRef => FormOf(ArgumentType.ImagesRef),
            AudioRef => FormOf(ArgumentType.AudioRef),
            FileRef => FormOf(ArgumentType.FileRef),
            JsonNode => "a JSON value",
            _ => $"a value of type {value.GetType().Name}",
        };

    public override string ToString() => $"{ArgumentTypes.NameOf(Type)}: {Value}";
}

/// <summary>A value with its name, as a message, a form or a step gives several (the photo, the budget…).</summary>
public sealed record NamedValue(string Name, TypedValue Value);

/// <summary>
/// Named values, in their order, each name once (whatever its case): what one element gives another in one go. The text of a message
/// is a value like the others. The typed reads (<see cref="Image"/>, <see cref="Number"/>…) say plainly which value is missing, or
/// which type it has when it is not the one expected; they never turn one type into another.
/// </summary>
[JsonConverter(typeof(TypedValuesJsonConverter))]
public sealed class TypedValues : IReadOnlyList<NamedValue>
{
    private readonly List<NamedValue> _items;

    public TypedValues(IEnumerable<NamedValue> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (string.IsNullOrWhiteSpace(item.Name))
                throw new TypedValueException("Every value has a name.");
            ArgumentNullException.ThrowIfNull(item.Value);
            if (!names.Add(item.Name))
                throw new TypedValueException($"The value '{item.Name}' is given twice.");
            _items.Add(item);
        }
    }

    public static TypedValues Empty { get; } = new([]);

    public static TypedValues Of(params (string Name, TypedValue Value)[] values) => new(values.Select(v => new NamedValue(v.Name, v.Value)));

    public int Count => _items.Count;

    public NamedValue this[int index] => _items[index];

    public IEnumerator<NamedValue> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public IEnumerable<string> Names => _items.Select(i => i.Name);

    public bool Contains(string name) => Find(name) is not null;

    public TypedValue? Find(string name) => _items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>The value named <paramref name="name"/>; a value that is not there is said plainly.</summary>
    public TypedValue Get(string name) => Find(name) ?? throw new TypedValueException($"No value '{name}' was given.");

    public string Text(string name) => As<string>(name, ArgumentType.Text);

    public decimal Number(string name) => As<decimal>(name, ArgumentType.Number);

    public bool Boolean(string name) => As<bool>(name, ArgumentType.Boolean);

    public DateOnly Date(string name) => As<DateOnly>(name, ArgumentType.Date);

    public DateTimeOffset DateTime(string name) => As<DateTimeOffset>(name, ArgumentType.DateTime);

    public string Choice(string name) => As<string>(name, ArgumentType.Choice);

    public IReadOnlyList<string> TextList(string name) => As<IReadOnlyList<string>>(name, ArgumentType.TextList);

    public ImageRef Image(string name) => As<ImageRef>(name, ArgumentType.ImageRef);

    public WorkflowImagesRef Images(string name) => As<WorkflowImagesRef>(name, ArgumentType.ImagesRef);

    public AudioRef Audio(string name) => As<AudioRef>(name, ArgumentType.AudioRef);

    public FileRef File(string name) => As<FileRef>(name, ArgumentType.FileRef);

    public IReadOnlyList<FileRef> Files(string name) => As<IReadOnlyList<FileRef>>(name, ArgumentType.FilesRef);

    public JsonNode Structured(string name) => As<JsonNode>(name, ArgumentType.Structured);

    public AssetReference Asset(string name) => As<AssetReference>(name, ArgumentType.AssetRef);

    public CredentialsReference Credentials(string name) => As<CredentialsReference>(name, ArgumentType.Credentials);

    private T As<T>(string name, ArgumentType expected)
    {
        var value = Get(name);
        return value.Type == expected
            ? (T)value.Value
            : throw new TypedValueException($"The value '{name}' is {TypedValue.FormOf(value.Type)}, not {TypedValue.FormOf(expected)}.");
    }
}

/// <summary>An asset of the workspace (a Data Table, a Knowledge Base…), by its id; its kind when it is known.</summary>
public sealed record AssetReference(string Id, string? Kind = null)
{
    public string Id { get; init; } = string.IsNullOrWhiteSpace(Id) ? throw new TypedValueException("An asset is given by its id: it cannot be empty.") : Id;
}

/// <summary>A connection of the workspace (its credentials), by its id: never its secrets.</summary>
public sealed record CredentialsReference(string Id)
{
    public string Id { get; init; } = string.IsNullOrWhiteSpace(Id) ? throw new TypedValueException("A connection is given by its id: it cannot be empty.") : Id;
}

/// <summary>A value that is not of the form its type says, a value missing, or of another type than the one expected: said plainly.</summary>
public sealed class TypedValueException(string message) : InvalidOperationException(message);
