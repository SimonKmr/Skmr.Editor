using Skmr.Editor.Data.Analysis;

namespace Skmr.Editor.Director.Rules
{
    public enum ExplanationKind { Scene, Visible, Track, Filter, Data, Variable }

    /// <summary>One step of the calculation of a value, for a single picture</summary>
    /// <param name="Name">Of the scene, track, filter, data or variable</param>
    /// <param name="Text">As written in the rules, without filters</param>
    /// <param name="Calculation">The same with values, such as 0.8 &lt; 6, and with its result if this is a number</param>
    public record ExplanationStep(ExplanationKind Kind, string Name, string Text, string Calculation)
    {
        /// <summary>How deep it is inside of another one</summary>
        public int Level { get; init; }

        /// <summary>Whether something is selected, null if it is only a number or if it is unknown</summary>
        public bool? IsSelected { get; init; }

        /// <summary>The calculation is true or false, a scene can still be selected for another reason</summary>
        public bool IsCondition { get; init; }

        /// <summary>A filter that did not change the value</summary>
        public bool IsUnchanged { get; init; }

        /// <summary>Why the result is like this</summary>
        public string? Note { get; init; }

        /// <summary>What was measured, only for <see cref="ExplanationKind.Data"/></summary>
        public DataInfo? Data { get; init; }

        /// <summary>The number itself, null if there is none or if it is unknown</summary>
        public float? Value { get; init; }
    }

    /// <summary>How the value of a scene or track is calculated for one picture</summary>
    /// <param name="Steps">First the result, then everything it needs, and at the end what was measured and the variables</param>
    public record Explanation(string Name, int Picture, IReadOnlyList<ExplanationStep> Steps);
}
