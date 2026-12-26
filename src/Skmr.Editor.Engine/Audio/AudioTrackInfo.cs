namespace Skmr.Editor.Engine.Audio
{
    /// <summary>One of the sounds in a file. Recordings of games can have several ones, for example for the game and the microphone.</summary>
    /// <param name="Index">For <see cref="AudioFile.Open(string, int)"/></param>
    /// <param name="Name">As it is written in the file, empty if it does not contain one</param>
    public record AudioTrackInfo(int Index, string Name);
}
