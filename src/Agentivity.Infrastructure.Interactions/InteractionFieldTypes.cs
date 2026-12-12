using Agentivity.Domain.Arguments;

namespace Agentivity.Infrastructure.Interactions;

/// <summary>
/// The fields of a question in the one vocabulary of the platform (<see cref="ArgumentType"/>): a field asks for a value of that
/// type. A long text is a text (its field is only shown taller).
/// </summary>
public static class InteractionFieldTypes
{
    public static ArgumentType ArgumentTypeOf(InteractionFieldType field) =>
        field switch
        {
            InteractionFieldType.Text or InteractionFieldType.MultilineText => ArgumentType.Text,
            InteractionFieldType.Number => ArgumentType.Number,
            InteractionFieldType.Boolean => ArgumentType.Boolean,
            InteractionFieldType.Choice => ArgumentType.Choice,
            InteractionFieldType.Date => ArgumentType.Date,
            InteractionFieldType.File => ArgumentType.FileRef,
            InteractionFieldType.Image => ArgumentType.ImageRef,
            InteractionFieldType.Images => ArgumentType.ImagesRef,
            InteractionFieldType.Files => ArgumentType.FilesRef,
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, "A field of a question with no type of the platform."),
        };
}
