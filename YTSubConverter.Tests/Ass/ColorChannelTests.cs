using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using YTSubConverter.Shared;
using YTSubConverter.Shared.Formats;
using YTSubConverter.Shared.Formats.Ass;

namespace YTSubConverter.Tests.Ass
{
    /// <summary>
    /// Color and alpha of \t are separate (like in libass), and the optional fade without a shadow trail
    /// (<see cref="YttDocument.FadeShadowCutoff"/>)
    /// </summary>
    [TestFixture]
    public class ColorChannelTests : IntegrationTestsBase
    {
        private const string Header =
            "[Script Info]\n" +
            "ScriptType: v4.00+\n" +
            "PlayResX: 384\n" +
            "PlayResY: 288\n" +
            "\n" +
            "[V4+ Styles]\n" +
            "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n" +
            "Style: Default,Roboto,15,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,2,0,2,10,10,10,1\n" +
            "Style: Shadow,Roboto,15,&H0000FFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,2,2,2,10,10,10,1\n" +
            "\n" +
            "[Events]\n" +
            "Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n";

        private static YttDocument Convert(string text, string style = "Default")
        {
            string ass = Header + $"Dialogue: 0,0:00:01.00,0:00:03.00,{style},,0,0,0,,{text}\n";
            AssDocument assDoc = new AssDocument(new StringReader(ass), AssStyleOptionsList.LoadFromString(Resources.DefaultStyleOptions));
            return new YttDocument(assDoc);
        }

        private static string Save(YttDocument doc)
        {
            using StringWriter writer = new StringWriter();
            doc.Save(writer);
            return writer.ToString();
        }

        [Test]
        public void AlphaTagKeepsColorTransform()
        {
            // The \alpha after the \t(\3c) used to remove the outline color change
            Section section = Convert(@"{\t(\3c&HAF00B2&)}{\alpha&HFF&\t(0,40,\alpha&H00&)}A").Lines.Last().Sections[0];
            Color outline = section.ShadowColors[ShadowType.Glow];
            Assert.That(outline.R, Is.GreaterThan(0x90));
            Assert.That(outline.B, Is.GreaterThan(0x90));
            Assert.That(section.ForeColor.A, Is.EqualTo(255));
        }

        [Test]
        public void ColorTagKeepsAlphaTransform()
        {
            // The \c after the \t(\alpha) used to remove the fade in, so the letter never appeared
            Section section = Convert(@"{\alpha&HFF&\t(0,500,\alpha&H00&)\c&H3B3B3B&}P").Lines.Last().Sections[0];
            Assert.That(section.ForeColor.A, Is.EqualTo(255));
            Assert.That(section.ForeColor.ToArgb() & 0xFFFFFF, Is.EqualTo(0x3B3B3B));
        }

        [Test]
        public void ColorAndAlphaTransformsRunTogether()
        {
            Section section = Convert(@"{\alpha&HFF&\t(0,1000,\alpha&H00&)\t(0,2000,\c&H0000FF&)}A").Lines.Last().Sections[0];
            Assert.That(section.ForeColor.A, Is.EqualTo(255));
            Assert.That(section.ForeColor.R, Is.GreaterThan(0xF0));
            Assert.That(section.ForeColor.G, Is.LessThan(0x10));
        }

        [TestCase("Default", 102)]
        [TestCase("Shadow", 57)] // Two copies (outline and shadow), each with a fraction of the opacity: 1 - (1 - 0.4)^(1/2)
        public void FadeWithoutShadowTrail(string style, int copyCutoff)
        {
            YttDocument withTrail = Convert(@"{\fad(500,500)}Text", style);
            Assert.That(GetPens(Save(withTrail)).Any(p => GetOpacity(p) < 102 && p.Contains(" et=")), Is.True);

            YttDocument doc = Convert(@"{\fad(500,500)}Text", style);
            doc.FadeShadowCutoff = 40;
            string ytt = Save(doc);
            string[] pens = GetPens(ytt);

            // Below 40%, no shadow or outline
            Assert.That(pens.Where(p => GetOpacity(p) < copyCutoff).Any(p => p.Contains(" et=")), Is.False);

            // Above it, the outline goes from black to the text color
            Assert.That(pens.Any(p => Regex.IsMatch(p, @"ec=""#(?!000000|FEFEFE)[0-9A-F]{6}""")), Is.True);
        }

        private static string[] GetPens(string ytt)
        {
            return Regex.Matches(ytt, @"<pen [^>]*>").Cast<Match>().Select(m => m.Value).ToArray();
        }

        private static int GetOpacity(string pen)
        {
            Match match = Regex.Match(pen, @" fo=""(\d+)""");
            return match.Success ? int.Parse(match.Groups[1].Value) : 255;
        }
    }
}
