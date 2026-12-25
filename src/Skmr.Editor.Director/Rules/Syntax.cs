namespace Skmr.Editor.Director.Rules
{
    // What is written in a rule file, names and types are not checked yet

    internal abstract record ExpressionSyntax(Position Position);
    internal record LiteralSyntax(Position Position, Expression Value) : ExpressionSyntax(Position);
    internal record NameSyntax(Position Position, string Name) : ExpressionSyntax(Position);
    internal record CallSyntax(Position Position, string Name, IReadOnlyList<ExpressionSyntax> Arguments) : ExpressionSyntax(Position)
    {
        /// <summary>As it is written, only known for filters</summary>
        public IReadOnlyList<Token> Source { get; init; } = [];
    }
    internal record UnarySyntax(Position Position, string Operator, ExpressionSyntax Operand) : ExpressionSyntax(Position);
    internal record BinarySyntax(Position Position, string Operator, ExpressionSyntax Left, ExpressionSyntax Right) : ExpressionSyntax(Position);

    internal abstract record StatementSyntax(Token Name);
    internal record VariableSyntax(Token Name, string? Label, Token Type, LiteralSyntax Value, LiteralSyntax? Minimum, LiteralSyntax? Maximum, int ValueStart, int ValueEnd) : StatementSyntax(Name);
    internal record TrackSyntax(Token Name, ExpressionSyntax Value, IReadOnlyList<CallSyntax> Filters) : StatementSyntax(Name)
    {
        /// <summary>The value as it is written, without filters</summary>
        public IReadOnlyList<Token> Source { get; init; } = [];
    }

    internal record SceneSyntax(Token Name, ExpressionSyntax Value, ExpressionSyntax? Visible) : StatementSyntax(Name)
    {
        /// <summary>The value and the condition as they are written</summary>
        public IReadOnlyList<Token> Source { get; init; } = [];
        public IReadOnlyList<Token> VisibleSource { get; init; } = [];
    }

    /// <param name="Name">The word film itself</param>
    internal record FilmSyntax(Token Name, ExpressionSyntax? MaxLength) : StatementSyntax(Name);
}
