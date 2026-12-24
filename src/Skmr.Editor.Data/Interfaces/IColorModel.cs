namespace Skmr.Editor.Data.Interfaces
{
    public interface IColorModel
    {
        static abstract int SizeInBytes { get; }

        void WriteTo(Span<byte> destination, int start);
    }
}
