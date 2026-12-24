namespace Skmr.Editor.Director.Rules
{
    // What is written in a rule file, names and types are not checked yet

    internal abstract record ExpressionSyntax(Position Position);
    internal record LiteralSyntax(Position Position, Expression Value) : ExpressionSyntax(Position);
    internal record NameSyntax(Position Position, string Name) : ExpressionSyntax(Position);
    internal record CallSyntax(Position Position, string Name, IReadOnlyList<ExpressionSyntax> Arguments) : ExpressionSyntax(Position);
    internal record FilterSyntax(ExpressionSyntax Input, CallSyntax Filter) : ExpressionSyntax(Filter.Position);
    internal record UnarySyntax(Position Position, string Operator, ExpressionSyntax Operand) : ExpressionSyntax(Position);
    internal record BinarySyntax(Position Position, string Operator, ExpressionSyntax Left, ExpressionSyntax Right) : ExpressionSyntax(Position);

    internal abstract record StatementSyntax(Token Name);
    internal record VariableSyntax(Token Name, string? Label, Token Type, LiteralSyntax Value, LiteralSyntax? Minimum, LiteralSyntax? Maximum, int ValueStart, int ValueEnd) : StatementSyntax(Name);
    internal record TrackSyntax(Token Name, ExpressionSyntax Value) : StatementSyntax(Name);
    internal record SceneSyntax(Token Name, ExpressionSyntax Condition, IReadOnlyList<OptionSyntax> Options, bool IsKept) : StatementSyntax(Name);
    internal record OptionSyntax(Token Name, ExpressionSyntax Value);
}
