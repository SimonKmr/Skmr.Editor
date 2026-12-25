namespace Skmr.Editor.Director.Rules
{
    /// <summary>A place in a rule file, both start at 1</summary>
    public readonly record struct Position(int Line, int Column) : IComparable<Position>
    {
        public int CompareTo(Position other) => (Line, Column).CompareTo((other.Line, other.Column));
        public override string ToString() => $"{Line}:{Column}";
    }

    /// <summary>An error in a rule file</summary>
    public record Problem(Position Position, string Message)
    {
        /// <summary>Of the wrong word, at least 1</summary>
        public int Length { get; init; } = 1;

        /// <summary>What was probably meant instead of the wrong word, null if nothing is similar</summary>
        public string? Suggestion { get; init; }

        public override string ToString() => $"{Position}  {Message}";
    }

    /// <summary>Ends the current statement, the others are still checked</summary>
    internal class RuleException(Position position, string message, string? suggestion = null) : Exception(message)
    {
        public Problem Problem { get; } = new(position, message) { Suggestion = suggestion };
    }
}
