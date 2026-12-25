namespace Skmr.Editor.Director.Rules
{
    public enum DefinitionKind { Variable, Track, Scene, Film }

    /// <summary>A statement of a rule file</summary>
    /// <param name="Line">Its first line, starts at 1</param>
    /// <param name="LastLine">Together with its filters or its block</param>
    public record Definition(DefinitionKind Kind, string Name, int Line, int LastLine);
}
