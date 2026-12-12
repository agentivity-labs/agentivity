namespace Agentivity.Infrastructure.Arguments;

/// <summary>
/// A text between <c>{{ }}</c> that names a step and is then not a path to one of its values (<c>read_inbox.count &gt; 0</c>):
/// <c>{{ }}</c> reads a value, it computes nothing. The step that has it stops, saying so, instead of going on with half of it.
/// </summary>
public sealed class InvalidExpressionException(string expression)
    : InvalidOperationException(
        $"'{{{{ {expression} }}}}' is not a value to read: {{{{ }}}} reads a value by its path (a step's id, then its fields, such as {{{{ read_inbox.count }}}}) and computes nothing. To test it, use a row of the If step's conditions (field, operator, value).")
{
    public string Expression { get; } = expression;
}
