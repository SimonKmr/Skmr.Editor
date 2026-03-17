using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Skmr.Editor.MotionGraphics.UI.Views.Preview;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    internal class PreviewControl : NativeControlHost
    {
        private SdlLayer window;
        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            var handle = base.CreateNativeControlCore(parent);
            window = new SdlLayer(handle.Handle);
            window.Render();

            return handle;
        }
        
        public void Update(byte[] bytes)
        {
            window.Update(bytes, 1920, 1080);
            window.Render();
        }
    }
}
