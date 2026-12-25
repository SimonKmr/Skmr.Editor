using Avalonia.Controls;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.UI.Components;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>The curve after the selected keyframes. Always at the same place, so that the preview does not change its size with the selection.</summary>
    internal class EasingControl : UserControl
    {
        private readonly MainViewModel vm;
        private readonly EasingEditor editor = new("Easing", isFade: false);

        public EasingControl(MainViewModel vm)
        {
            this.vm = vm;
            Background = Palette.Background;
            Content = new ScrollViewer { Content = editor };
            editor.ValueChanged += vm.Keyframes.ChangeEasing;
            editor.Completed += vm.Keyframes.CompleteEasing;
            vm.Document.Changed += _ => Refresh();
            Refresh();
        }

        private void Refresh()
        {
            if (vm.Compositions.IsVideo) return;
            var easings = vm.Keyframes.GetEasings();
            editor.Show(easings.Count switch
            {
                0 when vm.Keyframes.Selected.Count == 0 => "Select a keyframe in the timeline to change how the value moves to the next one",
                0 => "There is no other keyframe after the selected one. Select the one before it, the curve is between both.",
                1 => "From the selected keyframe to the next one",
                _ => "The selected keyframes have different curves, a change applies to all of them",
            }, easings.FirstOrDefault());
        }
    }
}
