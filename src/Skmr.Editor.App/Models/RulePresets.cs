using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Models
{
    /// <summary>Which parts of the videos can fill gaps. The language is explained in RULES.md of Skmr.Editor.Director.</summary>
    /// <param name="Source">Name of a preset or path of a file from which the text comes. The text can be different from it.</param>
    public record PlanRules(string Source, string Text);

    /// <summary>Rules that always exist</summary>
    public static class RulePresets
    {
        // Motion is the difference between two pictures in percent. A camera on a tripod has about 1, one in a hand 3, and cuts more than 10.
        /// <summary>The first one is the default</summary>
        public static IReadOnlyList<PlanRules> All { get; } =
        [
            Create("Calm footage", """
                // Only calm parts in which something happens fill the gaps
                var calm: f32 = 6 {
                    label = "Most movement"
                    range = 0.5..20
                }

                track steady = Track::Motion < calm
                    |> Filter::MinDuration(1s)

                track alive = Track::Motion >= 0.1
                    |> Filter::Margin(1s)

                scene usable = steady * alive

                """),
            Create("Lively footage", """
                // Only parts in which a lot happens fill the gaps
                var lively: f32 = 3 {
                    label = "Least movement"
                    range = 0.5..20
                }

                var smoothing: Duration = 2s {
                    label = "Smoothing"
                    range = 0s..10s
                }

                var cut: f32 = 15 {
                    label = "Movement of a cut"
                    range = 5..40
                }

                track uncut = Track::Motion < cut

                // Cuts also change the picture, but nothing happens in them
                track action = Track::Motion * uncut
                    |> Filter::MovingAverage(smoothing)
                    |> Filter::AtLeast(lively)
                    |> Filter::MinDuration(1s)

                scene usable = action * uncut

                """),
            Create("Everything between cuts", """
                // Only cuts are left out, so that no clip contains one
                var cut: f32 = 12 {
                    label = "Movement of a cut"
                    range = 5..40
                }

                scene usable = Track::Motion < cut

                """),
        ];

        // The line endings of this file depend on the settings of Git
        private static PlanRules Create(string name, string text) => new(name, text.ReplaceLineEndings("\n"));

        /// <returns>null if there is none with this name</returns>
        public static PlanRules? Find(string source) => All.FirstOrDefault(x => x.Source == source);
    }
}
