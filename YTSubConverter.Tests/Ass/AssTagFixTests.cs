using System.IO;
using System.Linq;
using NUnit.Framework;
using YTSubConverter.Shared;
using YTSubConverter.Shared.Formats;
using YTSubConverter.Shared.Formats.Ass;

namespace YTSubConverter.Tests.Ass
{
    /// <summary>
    /// Tag behaviors that now follow libass/VSFilter (what Aegisub shows)
    /// </summary>
    [TestFixture]
    public class AssTagFixTests : IntegrationTestsBase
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
            "\n" +
            "[Events]\n" +
            "Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n";

        private static YttDocument Convert(string text, string start = "0:00:01.00", string end = "0:00:03.00")
        {
            string ass = Header + $"Dialogue: 0,{start},{end},Default,,0,0,0,,{text}\n";
            AssDocument assDoc = new AssDocument(new StringReader(ass), AssStyleOptionsList.LoadFromString(Resources.DefaultStyleOptions));
            return new YttDocument(assDoc);
        }

        private static string ConvertToYtt(string text, string start = "0:00:01.00", string end = "0:00:03.00")
        {
            using StringWriter writer = new StringWriter();
            Convert(text, start, end).Save(writer);
            return writer.ToString();
        }

        [Test]
        public void TwoValueFadeIsSimpleFade()
        {
            Assert.That(ConvertToYtt(@"{\fade(300,300)}Text"), Is.EqualTo(ConvertToYtt(@"{\fad(300,300)}Text")));
            Assert.That(ConvertToYtt(@"{\fade(300,300)}Text"), Is.Not.EqualTo(ConvertToYtt(@"Text")));
        }

        [Test]
        public void FirstFadeWins()
        {
            Assert.That(ConvertToYtt(@"{\fad(300,0)\fade(0,500)}Text"), Is.EqualTo(ConvertToYtt(@"{\fad(300,0)}Text")));
            Assert.That(ConvertToYtt(@"{\fade(0,500)}{\fad(300,0)}Text"), Is.EqualTo(ConvertToYtt(@"{\fade(0,500)}Text")));
        }

        [Test]
        public void FirstPositionOrMoveWins()
        {
            Assert.That(ConvertToYtt(@"{\pos(100,100)\move(10,10,300,200)}Text"), Is.EqualTo(ConvertToYtt(@"{\pos(100,100)}Text")));
            Assert.That(ConvertToYtt(@"{\move(10,10,300,200)}{\pos(100,100)}Text"), Is.EqualTo(ConvertToYtt(@"{\move(10,10,300,200)}Text")));
        }

        [Test]
        public void MoveWithZeroTimesMovesDuringWholeLine()
        {
            Assert.That(ConvertToYtt(@"{\move(10,10,300,200,0,0)}Text"), Is.EqualTo(ConvertToYtt(@"{\move(10,10,300,200)}Text")));
        }

        [Test]
        public void MoveReachesDestinationWhenFadeOutStartsRightAfter()
        {
            // 630 ms line: the \move ends at 430 ms, exactly when the 200 ms fade out starts
            YttDocument moved = Convert(@"{\fad(0,200)\move(300,200,100,200,0,430)}a", "0:00:01.00", "0:00:01.63");
            YttDocument still = Convert(@"{\fad(0,200)\pos(100,200)}a", "0:00:01.00", "0:00:01.63");
            Assert.That(moved.Lines.Last().Position, Is.EqualTo(still.Lines.Last().Position));
        }

        [Test]
        public void UpperCaseKIsFillKaraoke()
        {
            Assert.That(ConvertToYtt(@"{\K50}Ka{\K50}ra"), Is.EqualTo(ConvertToYtt(@"{\kf50}Ka{\kf50}ra")));
        }

        [Test]
        public void FillKaraokeChangesColorGradually()
        {
            YttDocument k = Convert(@"{\k100}Ka{\k100}ra");
            YttDocument kf = Convert(@"{\kf100}Ka{\kf100}ra");
            Assert.That(kf.Lines.Count, Is.GreaterThan(k.Lines.Count));
        }

        [Test]
        public void MixedKaraokeTagsKeepTiming()
        {
            // Before, \kf and \ko were ignored and the syllables after them lost their timing
            YttDocument mixed = Convert(@"{\k50}Ka{\ko50}ra{\k50}o{\k50}ke");
            YttDocument plain = Convert(@"{\k50}Ka{\k50}ra{\k50}o{\k50}ke");
            Assert.That(mixed.Lines.Select(l => l.Start), Is.EqualTo(plain.Lines.Select(l => l.Start)));
        }

        [Test]
        public void OutlineKaraokeHasNoOutlineBeforeSung()
        {
            YttDocument ko = Convert(@"{\k50}Ka{\ko50}ra");
            Line firstStep = ko.Lines.First();
            Assert.That(firstStep.Sections.Last().ShadowColors.ContainsKey(ShadowType.Glow), Is.False);
            Assert.That(ko.Lines.Last().Sections.Last().ShadowColors.ContainsKey(ShadowType.Glow), Is.True);
        }
    }
}
