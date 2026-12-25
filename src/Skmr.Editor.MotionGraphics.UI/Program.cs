using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Skmr.Editor.MotionGraphics.UI.Cameras;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views;
using Skmr.Editor.UI.Components;
using System;

namespace Skmr.Editor.MotionGraphics.UI
{
    internal sealed class Program
    {
        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args)
        {
            var lifetime = new ClassicDesktopStyleApplicationLifetime { Args = args, ShutdownMode = ShutdownMode.OnMainWindowClose };

            AppBuilder.Configure<Application>()
                .UsePlatformDetect()
                .WithInterFont()
                .AfterSetup(b => Setup(b.Instance!))
                .SetupWithLifetime(lifetime);

            lifetime.MainWindow = CreateWindow(new MainViewModel());
            lifetime.Start(args);
            WindowsCameras.WaitUntilClosed(TimeSpan.FromSeconds(3));
        }

        public static void Setup(Application application) => EditorTheme.Apply(application);

        public static Window CreateWindow(MainViewModel viewModel) => new()
        {
            Title = "Motion Graphics",
            Width = 1600,
            Height = 900,
            MinWidth = 1000,
            MinHeight = 500,
            Content = new MainView(viewModel),
        };
    }
}
