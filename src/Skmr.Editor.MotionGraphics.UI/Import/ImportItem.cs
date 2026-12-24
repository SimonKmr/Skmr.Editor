using Skmr.Editor.MotionGraphics.UI.Models;
using System.IO;

namespace Skmr.Editor.MotionGraphics.UI.Import
{
    /// <summary>Something that can be selected on the page for the import. Each kind has its own panel.</summary>
    public abstract record ImportItem;

    public record PassageItem(string Text, int Number) : ImportItem;

    public record FileItem(string Path, FileKind Kind) : ImportItem;

    /// <summary>A link to a file that was not found</summary>
    public record MissingItem(string Link) : ImportItem;

    /// <summary>Becomes a motion graphic</summary>
    /// <param name="Block">Kind of the block, see <see cref="BlockKinds"/></param>
    /// <param name="Key">Finds the block again after the script was changed</param>
    public abstract record GraphicItem(string Block, string Key) : ImportItem
    {
        public abstract string Name { get; }
        public abstract TemplateContent CreateContent();
    }

    public record HeadingItem(string Text, int Level) : GraphicItem(BlockKinds.GetHeading(Level), $"{BlockKinds.GetHeading(Level)} {Text}")
    {
        public override string Name => Text;
        public override TemplateContent CreateContent() => new(Text);
    }

    public record PictureItem(string Path) : GraphicItem(BlockKinds.Picture, $"{BlockKinds.Picture} {System.IO.Path.GetFileName(Path)}")
    {
        public override string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public override TemplateContent CreateContent() => new(Name, Path);
    }

    /// <summary>The kinds of blocks for which a template can be chosen</summary>
    public static class BlockKinds
    {
        public const string Picture = "picture";

        public static string[] All { get; } = ["#", "##", "###", Picture];

        public static string GetHeading(int level) => new('#', level);

        public static string GetDefaultTemplate(string block) => block switch
        {
            "#" => DefaultTemplates.Title,
            "##" => DefaultTemplates.Section,
            Picture => DefaultTemplates.Picture,
            _ => "",
        };
    }
}
