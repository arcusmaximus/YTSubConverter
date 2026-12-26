using System;
using System.Drawing;
using System.IO;
using System.Linq;
using NUnit.Framework;
using YTSubConverter.Shared;
using YTSubConverter.Shared.Formats;
using YTSubConverter.Shared.Formats.Ass;
using YTSubConverter.Shared.Formats.Ttml;

namespace YTSubConverter.Tests
{
    [TestFixture]
    public class NewFormatTests : IntegrationTestsBase
    {
        private const string Srv3 =
            @"<?xml version=""1.0"" encoding=""utf-8""?><timedtext format=""3""><head>" +
            @"<pen id=""0"" fc=""#FF0000"" fo=""254"" b=""1""/><pen id=""1"" fc=""#00FF00"" fo=""128""/>" +
            @"<ws id=""0"" ju=""0""/><wp id=""0"" ap=""0"" ah=""10"" av=""20""/>" +
            @"</head><body>" +
            @"<p t=""1000"" d=""2000"" wp=""0"" ws=""0""><s p=""0"">Red </s><s p=""1"" t=""500"">green</s></p>" +
            @"<p t=""4000"" d=""1000""><s p=""1"">Second</s></p>" +
            @"</body></timedtext>";

        private const string Json3 =
            @"{ ""wireMagic"": ""pb3"", " +
            @"""pens"": [ { ""fcForeColor"": 16711680, ""foForeAlpha"": 254, ""bAttr"": 1 }, { ""fcForeColor"": 65280, ""foForeAlpha"": 128 } ], " +
            @"""wsWinStyles"": [ { ""juJustifCode"": 0 } ], " +
            @"""wpWinPositions"": [ { ""apPoint"": 0, ""ahHorPos"": 10, ""avVerPos"": 20 } ], " +
            @"""events"": [ " +
            @"{ ""tStartMs"": 0, ""dDurationMs"": 9000, ""id"": 1, ""wpWinPosId"": 0 }, " +
            @"{ ""tStartMs"": 1000, ""dDurationMs"": 2000, ""wpWinPosId"": 0, ""wsWinStyleId"": 0, ""segs"": [ { ""utf8"": ""Red "", ""pPenId"": 0 }, { ""utf8"": ""green"", ""pPenId"": 1, ""tOffsetMs"": 500 } ] }, " +
            @"{ ""tStartMs"": 4000, ""dDurationMs"": 1000, ""segs"": [ { ""utf8"": ""Second"", ""pPenId"": 1 } ] } " +
            @"] }";

        private static string Save(SubtitleDocument doc)
        {
            using StringWriter writer = new StringWriter();
            doc.Save(writer);
            return writer.ToString();
        }

        [Test]
        public void Json3IsReadLikeSrv3()
        {
            YttDocument fromJson3 = new Json3Document(new StringReader(Json3));
            YttDocument fromSrv3 = new YttDocument(new StringReader(Srv3));
            Assert.That(Save(new AssDocument(fromJson3)), Is.EqualTo(Save(new AssDocument(fromSrv3))));
            Assert.That(fromJson3.Lines.Count, Is.EqualTo(2));
        }

        [Test]
        public void DetectsFormatByContent()
        {
            Assert.That(SubtitleDocument.DetectFormatFromText(Json3), Is.EqualTo(".json3"));
            Assert.That(SubtitleDocument.DetectFormatFromText(Srv3), Is.EqualTo(".ytt"));
            Assert.That(SubtitleDocument.DetectFormatFromText(@"<?xml version=""1.0""?><tt xmlns=""http://www.w3.org/ns/ttml""></tt>"), Is.EqualTo(".ttml"));
            Assert.That(SubtitleDocument.DetectFormatFromText("WEBVTT\n\n00:01.000 --> 00:02.000\nHi\n"), Is.EqualTo(".vtt"));
            Assert.That(SubtitleDocument.DetectFormatFromText("1\n00:00:01,000 --> 00:00:02,000\nHi\n"), Is.EqualTo(".srt"));
            Assert.That(SubtitleDocument.DetectFormatFromText("0:00:01.000,0:00:02.000\nHi\n"), Is.EqualTo(".sbv"));
            Assert.That(SubtitleDocument.DetectFormatFromText("[Script Info]\nScriptType: v4.00+\n\n[Events]\nDialogue: 0,0:00:01.00,0:00:02.00,Default,,0,0,0,,Hi\n"), Is.EqualTo(".ass"));
            Assert.That(SubtitleDocument.DetectFormatFromText("hello"), Is.Null);
        }

        [Test]
        public void LoadUsesContentInsteadOfExtension()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".txt");
            try
            {
                File.WriteAllText(path, Json3);
                Assert.That(SubtitleDocument.Load(path), Is.InstanceOf<Json3Document>());
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void ReadsVtt()
        {
            const string vtt =
                "WEBVTT\n" +
                "\n" +
                "STYLE\n" +
                "::cue(.red) { color: #FF0000; }\n" +
                "::cue(.box) { background-color: rgba(0,0,255,0.5); }\n" +
                "\n" +
                "NOTE a comment\n" +
                "\n" +
                "1\n" +
                "00:00:01.000 --> 00:00:03.000 line:0% position:10%,line-left align:start\n" +
                "<c.red>Red</c> <b>bold</b> <c.box>box</c> &amp; <00:00:02.000>later\n" +
                "\n" +
                "00:00:04.000 --> 00:00:05.000\n" +
                "<ruby>漢字<rt>かんじ</rt></ruby>\n";

            VttDocument doc = new VttDocument(new StringReader(vtt));
            Assert.That(doc.Lines.Count, Is.EqualTo(2));

            Line first = doc.Lines[0];
            Assert.That(first.Start, Is.EqualTo(SubtitleDocument.TimeBase.AddSeconds(1)));
            Assert.That(first.Text, Is.EqualTo("Red bold box & later"));
            Assert.That(first.AnchorPoint, Is.EqualTo(AnchorPoint.TopLeft));

            Section red = first.Sections.First(s => s.Text == "Red");
            Assert.That(red.ForeColor.ToArgb() & 0xFFFFFF, Is.EqualTo(0xFF0000));
            Assert.That(first.Sections.First(s => s.Text == "bold").Bold, Is.True);

            Section box = first.Sections.First(s => s.Text == "box");
            Assert.That(box.BackColor.B, Is.EqualTo(255));
            Assert.That(box.BackColor.A, Is.EqualTo(128));
            Assert.That(first.Sections.First(s => s.Text == "later").StartOffset, Is.EqualTo(TimeSpan.FromSeconds(1)));

            Line second = doc.Lines[1];
            Assert.That(second.Sections.Select(s => s.RubyPart), Is.EqualTo(new[] { RubyPart.Base, RubyPart.Parenthesis, RubyPart.TextBefore, RubyPart.Parenthesis }));
            Assert.That(second.Sections[0].Text, Is.EqualTo("漢字"));
            Assert.That(second.Sections[2].Text, Is.EqualTo("かんじ"));
        }

        [Test]
        public void YouTubeVttFromYtt()
        {
            // What YouTube serves (fmt=vtt) for a .ytt made by YTSubConverter: three identical copies (shadow layers),
            // padding between zwsp's and black text that was invisible in the .ytt
            const string cue =
                "00:00:01.285 --> 00:00:06.256\n" +
                "<c.colorA0AAB4>​​</c><c.colorFAFAFA>​ ​Tu <c.color000000>ru</c>​ ​</c><c.colorA0AAB4>​</c>\n" +
                "\n";
            string vtt = "WEBVTT\nKind: captions\nLanguage: pt-BR\n\n" + cue + cue + cue;

            VttDocument doc = new VttDocument(new StringReader(vtt));
            Assert.That(doc.Language, Is.EqualTo("pt-BR"));
            Assert.That(doc.Lines.Count, Is.EqualTo(1));
            Assert.That(doc.Lines[0].Sections.First(s => s.Text == "ru").ForeColor.A, Is.EqualTo(0));
            Assert.That(doc.Lines[0].Sections.First(s => s.Text.StartsWith("Tu")).ForeColor.A, Is.GreaterThan(0));
        }

        [Test]
        public void VttRoundTrip()
        {
            YttDocument source = new YttDocument(new StringReader(Srv3));
            string vtt = Save(new VttDocument(source));
            Assert.That(vtt, Does.StartWith("WEBVTT"));

            VttDocument read = new VttDocument(new StringReader(vtt));
            Assert.That(read.Lines.Select(l => l.Text), Is.EqualTo(source.Lines.Select(l => l.Text)));
            Assert.That(read.Lines.Select(l => l.Start), Is.EqualTo(source.Lines.Select(l => l.Start)));
            Assert.That(read.Lines[0].Sections[0].Bold, Is.True);
            Assert.That(read.Lines[0].Sections[1].StartOffset, Is.EqualTo(TimeSpan.FromMilliseconds(500)));
            Assert.That(read.Lines[0].AnchorPoint, Is.EqualTo(AnchorPoint.TopLeft));
        }

        [Test]
        public void YouTubeTtmlFromYtt()
        {
            const string p =
                @"<p begin=""00:00:01.185"" end=""00:00:01.819"" style=""s2""><span style=""s3"">" + "​" + @"</span>" + "​" +
                @"<span style=""s4"">" + "​ ​" + @"ru</span><span style=""s5"">ka</span><span style=""s3"">" + "​" + @"</span></p>";
            string ttml =
                @"<?xml version=""1.0"" encoding=""utf-8"" ?>" +
                @"<tt xml:lang=""de-DE"" xmlns=""http://www.w3.org/ns/ttml"" xmlns:tts=""http://www.w3.org/ns/ttml#styling"" xmlns:ttp=""http://www.w3.org/ns/ttml#parameter"" ttp:profile=""http://www.w3.org/TR/profile/sdp-us"">" +
                @"<head><styling>" +
                @"<style xml:id=""s1"" tts:textAlign=""center"" tts:extent=""90% 90%"" tts:origin=""5% 5%"" tts:displayAlign=""after""/>" +
                @"<style xml:id=""s2"" tts:fontSize="".72c"" tts:backgroundColor=""black"" tts:color=""white""/>" +
                @"<style xml:id=""s3"" tts:color=""#A0AAB4""/>" +
                @"<style xml:id=""s4"" tts:color=""#BAFAFE""/>" +
                @"<style xml:id=""s5"" tts:color=""#000000""/>" +
                @"</styling><layout><region xml:id=""r1"" style=""s1""/></layout></head>" +
                @"<body region=""r1""><div>" + p + p + p + @"</div></body></tt>";

            TtmlDocument doc = new TtmlDocument(new StringReader(ttml));
            Assert.That(doc.Lines.Count, Is.EqualTo(1));
            Line line = doc.Lines[0];
            Assert.That(line.Text, Is.EqualTo("ruka"));
            Assert.That(line.Sections.First(s => s.Text == "ru").ForeColor.A, Is.GreaterThan(0));
            Assert.That(line.Sections.First(s => s.Text == "ka").ForeColor.A, Is.EqualTo(0));
            Assert.That(line.Sections.All(s => s.BackColor.A == 0), Is.True);
        }
    }
}
