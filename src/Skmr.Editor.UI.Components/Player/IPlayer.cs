using Avalonia;
using SkiaSharp;
using System;

namespace Skmr.Editor.UI.Components.Player
{
    /// <summary>What a <see cref="PlayerView"/> shows</summary>
    public interface IPlayerPicture
    {
        /// <summary>In pixels, null if there is no picture</summary>
        PixelSize? Size { get; }

        /// <summary>Why the picture is not complete, null without problems. Read after <see cref="Draw"/></summary>
        string? Error { get; }

        /// <summary>It has to be drawn again</summary>
        event Action? Changed;

        /// <param name="canvas">Still contains the last picture. Exceptions are shown to the user</param>
        void Draw(SKCanvas canvas);
    }

    /// <summary>What <see cref="PlayerControls"/> control</summary>
    public interface IPlayback
    {
        bool CanPlay { get; }
        bool IsPlaying { get; }

        /// <summary>Where the two buttons next to the one for playing go to, for the user. Contains the key</summary>
        string PreviousName { get; }

        /// <inheritdoc cref="PreviousName"/>
        string NextName { get; }

        /// <summary><see cref="CanPlay"/> or <see cref="IsPlaying"/> changed</summary>
        event Action? StateChanged;

        void TogglePlaying();
        void GoToStart();
        void GoToPrevious();
        void GoToNext();
        void GoToEnd();
    }
}
