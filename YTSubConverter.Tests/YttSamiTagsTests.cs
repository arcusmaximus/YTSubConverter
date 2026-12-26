using System.IO;
using System.Linq;
using NUnit.Framework;
using YTSubConverter.Shared;
using YTSubConverter.Shared.Formats;
using YTSubConverter.Shared.Formats.Ass;

namespace YTSubConverter.Tests
{
    [TestFixture]
    public class YttSamiTagsTests : IntegrationTestsBase
    {
        private const string Ass =
            "[Script Info]\n" +
            "ScriptType: v4.00+\n" +
            "PlayResX: 1280\n" +
            "PlayResY: 720\n" +
            "\n" +
            "[V4+ Styles]\n" +
            "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n" +
            "Style: N,Arial,40,&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,2,10,10,10,1\n" +
            "\n" +
            "[Events]\n" +
            "Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
            "Dialogue: 0,0:00:01.00,0:00:30.00,N,,0,0,0,,Foi muito {\\b1}ousado{\\b0} da sua parte, {\\u1}sério{\\u0}.\n";

        private static string Convert(bool samiTags)
        {
            AssDocument assDoc = new AssDocument(new StringReader(Ass), AssStyleOptionsList.LoadFromString(Resources.DefaultStyleOptions));
            YttDocument yttDoc = new YttDocument(assDoc) { SamiTags = samiTags };
            using StringWriter writer = new StringWriter();
            yttDoc.Save(writer);
            return writer.ToString();
        }

        [Test]
        public void OffByDefault()
        {
            string ytt = Convert(false);
            Assert.That(ytt, Does.Not.Contain("&lt;b&gt;"));
            Assert.That(new YttDocument(new StringReader(ytt)).SamiTags, Is.False);
        }

        [Test]
        public void AddsHiddenTags()
        {
            string ytt = Convert(true);
            Assert.That(ytt, Does.Contain("&lt;b&gt;"));
            Assert.That(ytt, Does.Contain("&lt;/b&gt;"));
            Assert.That(ytt, Does.Contain("&lt;u&gt;"));
            Assert.That(ytt, Does.Contain("&lt;/u&gt;"));
            Assert.That(ytt, Does.Contain("‍"));
            Assert.That(ytt, Does.Match(@"<p [^>]*><s p=""\d+""></s>"));
        }

        [Test]
        public void ReadingRemovesTheTags()
        {
            YttDocument withTags = new YttDocument(new StringReader(Convert(true)));
            YttDocument withoutTags = new YttDocument(new StringReader(Convert(false)));
            Assert.That(withTags.Lines.Select(l => l.Text), Is.EqualTo(withoutTags.Lines.Select(l => l.Text)));
            Assert.That(withTags.Lines.Last().Sections.Any(s => s.Bold), Is.True);
        }
    }
}
