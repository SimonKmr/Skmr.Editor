namespace Skmr.Editor.Engine.Codecs.Aac
{
    internal enum WindowSequence
    {
        Long,
        /// Transition from long to short windows
        Start,
        /// Eight windows with 128 coefficients each
        Short,
        /// Transition from short to long windows
        Stop,
    }
}
