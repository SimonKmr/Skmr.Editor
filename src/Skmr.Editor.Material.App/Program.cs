using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.App.Views;
using Skmr.Editor.UI.Components;
using System;

namespace Skmr.Editor.Material.App
{
    internal sealed class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            WaveformCache.Folder = WaveformCache.DefaultFolder;
            var lifetime = new ClassicDesktopStyleApplicationLifetime { Args = args, ShutdownMode = ShutdownMode.OnMainWindowClose };

            AppBuilder.Configure<Application>()
                .UsePlatformDetect()
                .WithInterFont()
                .AfterSetup(b => Setup(b.Instance!))
                .SetupWithLifetime(lifetime);

            lifetime.MainWindow = CreateWindow(new MainViewModel(Settings.Load(Settings.DefaultPath)));
            lifetime.Start(args);
        }

        public static void Setup(Application application) => EditorTheme.Apply(application);

        public static Window CreateWindow(MainViewModel viewModel) => new()
        {
            Title = "Skmr.Editor – Material",
            Width = 1600,
            Height = 900,
            MinWidth = 1000,
            MinHeight = 500,
            Content = new MainView(viewModel),
        };
    }
}
