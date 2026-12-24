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
        public override string ToString() => $"{Position}  {Message}";
    }

    /// <summary>Ends the current statement, the others are still checked</summary>
    internal class RuleException(Position position, string message) : Exception(message)
    {
        public Problem Problem { get; } = new(position, message);
    }
}
