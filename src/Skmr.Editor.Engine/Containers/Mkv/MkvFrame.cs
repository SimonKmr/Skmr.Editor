namespace Skmr.Editor.Engine.Containers.Mkv
{
    /// <summary>
    /// Position of an encoded frame. The data is loaded with <see cref="MkvReader.ReadFrame"/>.
    /// </summary>
    public record MkvFrame(MkvTrack Track, TimeSpan Timestamp, bool IsKeyFrame, long Position, int Size);
}
