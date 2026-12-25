namespace Skmr.Editor.Director.Rules
{
    /// <summary>A filter that can be used in rules</summary>
    /// <param name="Name">Such as Filter::Margin</param>
    /// <param name="Example">A useful argument</param>
    public record Filter(string Name, string Example, string Description);
}
