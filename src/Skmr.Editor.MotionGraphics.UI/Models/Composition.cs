using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>Layers together with their length. A project contains the one of the video and any number of motion graphics, which can be used as templates.</summary>
    public class Composition(string name)
    {
        /// <summary>Templates are found by their name</summary>
        public string Name { get; set; } = name;

        /// <summary>In frames</summary>
        public int Length { get; set; } = 300;

        /// <summary>The first layer is in front</summary>
        public List<Layer> Layers { get; } = [];
    }
}
