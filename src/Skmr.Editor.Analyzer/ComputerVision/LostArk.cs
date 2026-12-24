using Emgu.CV;
using Emgu.CV.Structure;
using Emgu.CV.Util;
using Skmr.Editor.Data;
using Skmr.Editor.Data.Analysis;
using System.Drawing;

namespace Skmr.Editor.Analyzer.ComputerVision
{
    public class LostArk : IVision
    {
        public IReadOnlyList<string> FeatureNames => ["Healthbar"];

        // The mask and the size of the health bars belong to this resolution
        private const int ReferenceWidth = 1920;
        private const int ReferenceHeight = 1080;

        public static Feature[] GetHealthbarPositions(Frame<Data.Colors.RGB> image)
        {
            var positions = new List<Feature>();
            var scale = ReferenceHeight / (double)image.Height;

            // Dispose all the images, because else the ram clutters up
            using var original = new Image<Bgr, Byte>(image.ToBgrMap());
            using var img = scale == 1 ? original.Clone() : original.Resize(scale, Emgu.CV.CvEnum.Inter.Area);

            // Split off Red Segments
            using var imgHSV = img.Convert<Hsv, Byte>();
            using var imgRed = imgHSV.InRange(new Hsv(0, 170, 120), new Hsv(8, 255, 255));

            // Other aspect ratios move the border of the user interface sideways
            using var fullMask = GetLostArkMask();
            using var mask = new VectorOfPoint(Array.ConvertAll(fullMask.ToArray(), x => new Point(x.X * img.Width / ReferenceWidth, x.Y)));
            Utility.RegionOfInterest(imgRed, mask);

            Utility.AddPositionsToList(positions, imgRed);
            return positions.Select(x => scale == 1 ? x : x.Scale(1 / scale)).ToArray();
        }

        public static VectorOfPoint GetLostArkMask()
        {
            return new VectorOfPoint(new Point[]
            {
                new Point(300,150),
                new Point(1920,150),
                new Point(1920,900),
                new Point(300,900)
            });
        }
        public static VectorOfPoint GetLostArkMaskSmallUI()
        {
            return new VectorOfPoint(new Point[]
            {
                new Point(300,75),
                new Point(1660,75),
                new Point(1660,980),
                new Point(300,980)
            });
        }

        public Feature[] Detect(Frame<Data.Colors.RGB> image)
        {
            return GetHealthbarPositions(image);
        }
    }
}
