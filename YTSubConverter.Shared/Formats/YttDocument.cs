using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using YTSubConverter.Shared.Util;

namespace YTSubConverter.Shared.Formats
{
    public class YttDocument : SubtitleDocument
    {
        private const string ZeroWidthSpace = "\x200B";
        private const string ZeroWidthJoiner = "\x200D";
        private const string PaddingSpace = "\x200B \x200B"; // Surround with zwsp's so we can recognize and remove it during reverse conversion

        private static readonly Size ReferenceVideoDimensions = new(1280, 720);

        public YttDocument()
        {
        }

        public YttDocument(SubtitleDocument doc)
            : base(doc)
        {
        }

        public YttDocument(string filePath)
        {
            using StreamReader reader = new(filePath);
            Load(reader);
        }

        public YttDocument(Stream stream)
        {
            using StreamReader reader = new(stream, Encoding.UTF8, true, 1024, true);
            Load(reader);
        }

        public YttDocument(TextReader reader)
        {
            Load(reader);
        }

        /// <summary>
        /// Experimental, off by default: hide SAMI tags (&lt;b&gt;, &lt;i&gt;, &lt;u&gt;) in ruby parentheses so the
        /// mobile app shows bold/italic/underline, which it otherwise ignores. See <see cref="AddSamiTags(Line)"/>.
        /// </summary>
        public bool SamiTags
        {
            get;
            set;
        }

        /// <summary>
        /// Off by default (null): the opacity of the text, in percent, below which a fading line loses its shadows
        /// and outline (40 is a good value). YouTube has no shadow opacity, so a fading line normally keeps an opaque
        /// black outline around transparent text, leaving a dark trail. With this set:
        /// - while the text fades down to the cutoff, the outline's color goes from its own color to the text color;
        /// - dark offset shadows (soft, hard, bevel) become the automatic #222222 shadow, which follows the text opacity;
        /// - below the cutoff, all shadows are removed and the text fades out alone, like in libass;
        /// - a line duplicated for multiple shadow types gets a fraction of the text opacity in each copy,
        ///   so the copies add up to the requested opacity.
        /// See <see cref="LetShadowsFollowText"/>.
        /// </summary>
        public int? FadeShadowCutoff
        {
            get;
            set;
        }

        private readonly HashSet<Line> _samiTagLines = [];

        private void Load(TextReader reader)
        {
            XmlDocument doc = new() { PreserveWhitespace = true };
            doc.Load(reader);

            VideoDimensions = ReferenceVideoDimensions;

            XmlElement head = (XmlElement)doc.SelectSingleNode("/timedtext/head");
            ReadHead(
                head,
                out List<Line> positions,
                out List<Line> windowStyles,
                out List<Section> pens
            );

            bool awaitingAndroidHack = false;
            foreach (XmlElement elem in doc.SelectNodes("/timedtext/body/p"))
            {
                Line line = ReadLine(elem, positions, windowStyles, pens);
                if (line.Sections.Any(s => ColorUtil.IsDark(s.ForeColor)))
                {
                    awaitingAndroidHack = true;
                }
                else if (awaitingAndroidHack)
                {
                    awaitingAndroidHack = false;

                    Line prevLine = Lines.Last();
                    if (line.Sections.All(s => !ColorUtil.IsDark(s.ForeColor) && s.ForeColor.A == 0 && s.BackColor.A == 0 && s.ShadowColors.Count == 0) &&
                        line.Start == prevLine.Start && line.End == prevLine.End && line.Text == prevLine.Text)
                    {
                        continue;
                    }

                    prevLine.AndroidDarkTextHackAllowed = false;
                }

                Lines.Add(line);
            }

            if (awaitingAndroidHack)
                Lines.Last().AndroidDarkTextHackAllowed = false;

            MergeIdenticallyFormattedSections();
        }

        public override void Save(TextWriter textWriter)
        {
            CloseGaps();
            MergeSimultaneousLines();
            MergeIdenticallyFormattedSections();
            ApplyEnhancements();
            MergeIdenticallyFormattedSections();

            Dictionary<Line, int> positions = ExtractAttributes(Lines, new LinePositionComparer(this));
            Dictionary<Line, int> windowStyles = ExtractAttributes(Lines, new LineAlignmentComparer());
            Dictionary<Section, int> pens = ExtractAttributes(Lines.SelectMany(l => l.Sections), new NormalizedSectionFormatComparer());

            // Use LF instead of CRLF as the latter reportedly causes the iOS app to bug out
            using XmlWriter writer = XmlWriter.Create(textWriter, new XmlWriterSettings { NewLineChars = "\n", CloseOutput = false });
            writer.WriteStartElement("timedtext");
            writer.WriteAttributeString("format", "3");

            WriteHead(writer, positions, windowStyles, pens);
            WriteBody(writer, positions, windowStyles, pens);

            writer.WriteEndElement();
        }

        private void ReadHead(XmlElement headElement, out List<Line> positions, out List<Line> windowStyles, out List<Section> pens)
        {
            positions = [];
            windowStyles = [];
            pens = [];
            if (headElement == null)
                return;

            foreach (XmlElement elem in headElement.ChildNodes.OfType<XmlElement>())
            {
                switch (elem.LocalName)
                {
                    case "wp":
                        SetItemAtIndexSafe(positions, ReadWindowPosition(elem));
                        break;

                    case "ws":
                        SetItemAtIndexSafe(windowStyles, ReadWindowStyle(elem));
                        break;

                    case "pen":
                        SetItemAtIndexSafe(pens, ReadPen(elem));
                        break;
                }
            }
        }

        private (int, Line) ReadWindowPosition(XmlElement elem)
        {
            int id = elem.GetIntAttribute("id") ?? 0;
            Line position = new(TimeBase, TimeBase)
            {
                AnchorPoint = GetAnchorPoint(elem.GetIntAttribute("ap") ?? 7)
            };

            int ah = elem.GetIntAttribute("ah") ?? 0;
            int av = elem.GetIntAttribute("av") ?? 0;
            position.Position = GetPixelPosition(new Point(ah, av));
            return (id, position);
        }

        private static (int, Line) ReadWindowStyle(XmlElement elem)
        {
            int id = elem.GetIntAttribute("id") ?? 0;
            Line windowStyle = new(TimeBase, TimeBase);

            int printDirection = elem.GetIntAttribute("pd") ?? 0;
            int scrollDirection = elem.GetIntAttribute("sd") ?? 0;
            (windowStyle.HorizontalTextDirection, windowStyle.VerticalTextType) = GetTextDirections(printDirection, scrollDirection);
            return (id, windowStyle);
        }

        private static (int, Section) ReadPen(XmlElement elem)
        {
            int id = elem.GetIntAttribute("id") ?? 0;
            Section pen = new();

            int fontStyleId = elem.GetIntAttribute("fs") ?? 0;
            pen.Font = GetFontName(fontStyleId);
            pen.Scale = GetRealFontScale(elem.GetIntAttribute("sz") ?? 100);

            pen.Offset = GetOffsetType(elem.GetIntAttribute("of") ?? 1);
            pen.Bold = System.Convert.ToBoolean(elem.GetIntAttribute("b") ?? 0);
            pen.Italic = System.Convert.ToBoolean(elem.GetIntAttribute("i") ?? 0);
            pen.Underline = System.Convert.ToBoolean(elem.GetIntAttribute("u") ?? 0);

            Color fc = ColorUtil.FromHtml(elem.Attributes["fc"]?.Value ?? "#FFFFFF");
            int fo = elem.GetIntAttribute("fo") ?? 254;
            pen.ForeColor = ColorUtil.ChangeAlpha(fc, fo);

            Color bc = ColorUtil.FromHtml(elem.Attributes["bc"]?.Value ?? "#080808");
            int bo = elem.GetIntAttribute("bo") ?? 192;
            pen.BackColor = ColorUtil.ChangeAlpha(bc, bo);

            int et = elem.GetIntAttribute("et") ?? 0;
            if (et != 0)
            {
                ShadowType shadowType = GetEdgeType(et);
                Color shadowColor;
                XmlAttribute ecAttr = elem.Attributes["ec"];
                if (ecAttr != null)
                    shadowColor = ColorUtil.ChangeAlpha(ColorUtil.FromHtml(ecAttr.Value), 254);
                else
                    shadowColor = Color.FromArgb(fo, 0x22, 0x22, 0x22);

                pen.ShadowColors.Add(shadowType, shadowColor);
            }

            pen.RubyPart = GetRubyPart(elem.GetIntAttribute("rb") ?? 0);
            pen.Packed = System.Convert.ToBoolean(elem.GetIntAttribute("hg") ?? 0);
            return (id, pen);
        }

        private static Line ReadLine(XmlElement elem, List<Line> positions, List<Line> windowStyles, List<Section> pens)
        {
            int t = elem.GetIntAttribute("t") ?? 0;
            int d = elem.GetIntAttribute("d") ?? 5000;
            if (t == 1) // Reverse Android workaround (See WriteLine)
            {
                t--;
                d++;
            }

            DateTime start = TimeBase.AddMilliseconds(t);
            DateTime end = start.AddMilliseconds(d);
            Line line = new(start, end);

            Line position = GetItemAtIndexSafe(positions, elem.GetIntAttribute("wp"));
            if (position != null)
            {
                line.AnchorPoint = position.AnchorPoint;
                line.Position = position.Position;
            }

            Line windowStyle = GetItemAtIndexSafe(windowStyles, elem.GetIntAttribute("ws"));
            if (windowStyle != null)
            {
                line.HorizontalTextDirection = windowStyle.HorizontalTextDirection;
                line.VerticalTextType = windowStyle.VerticalTextType;
            }

            Section linePen = GetItemAtIndexSafe(pens, elem.GetIntAttribute("p"));
            line.Sections.AddRange(ReadSections(elem, pens, linePen));
            RemoveSamiTags(line);
            UndoWorkarounds(line);
            return line;
        }

        private static void UndoWorkarounds(Line line)
        {
            int i = 0;
            TimeSpan prevStartOffset = TimeSpan.Zero;
            while (i < line.Sections.Count)
            {
                Section section = line.Sections[i];
                if (Regex.IsMatch(section.Text, @"^[\r\n]+$") && line.Sections.Count > 1)
                {
                    if ((i > 0 && line.Sections[i - 1].Scale == section.Scale) || i == line.Sections.Count - 1)
                        line.Sections[i - 1].Text += section.Text;
                    else
                        line.Sections[i + 1].Text = section.Text + line.Sections[i + 1].Text;

                    section.Text = "";
                }

                if ((section.StartOffset - prevStartOffset).TotalMilliseconds < 10)
                {
                    section.StartOffset = prevStartOffset;
                    if (i > 0 && line.Sections[i - 1].Text.Length == 0)
                    {
                        line.Sections.RemoveAt(i - 1);
                        continue;
                    }
                    if (section.Text.Length == 0)
                    {
                        line.Sections.RemoveAt(i);
                        continue;
                    }
                }
                else
                {
                    prevStartOffset = section.StartOffset;
                }
                i += section.RubyPart == RubyPart.Base ? 4 : 1;
            }
        }

        private static IEnumerable<Section> ReadSections(XmlElement lineElem, List<Section> pens, Section linePen)
        {
            foreach (XmlNode sectionNode in lineElem.ChildNodes)
            {
                if (sectionNode.NodeType == XmlNodeType.Text)
                    yield return ReadTextSection(sectionNode, linePen);
                else if (sectionNode.NodeType == XmlNodeType.Element)
                    yield return ReadElementSection((XmlElement)sectionNode, pens, linePen);
            }
        }

        private static Section ReadTextSection(XmlNode node, Section linePen)
        {
            Section section = (Section)linePen?.Clone() ?? CreateDefaultSection();
            section.Text = node.Value.Replace(PaddingSpace, "").Replace(ZeroWidthSpace, "").ToCrlf();
            return section;
        }

        private static Section ReadElementSection(XmlElement elem, List<Section> pens, Section linePen)
        {
            int? penId = elem.GetIntAttribute("p");
            Section pen = GetItemAtIndexSafe(pens, penId) ?? linePen;
            Section section = (Section)pen?.Clone() ?? CreateDefaultSection();
            section.Text = elem.InnerText.Replace(PaddingSpace, "").Replace(ZeroWidthSpace, "").ToCrlf();

            int? startOffsetMs = elem.GetIntAttribute("t");
            if (startOffsetMs != null)
                section.StartOffset = TimeSpan.FromMilliseconds(startOffsetMs.Value);

            return section;
        }

        private static Section CreateDefaultSection()
        {
            return new Section
                   {
                       Font = "Roboto",
                       BackColor = Color.FromArgb(192, 8, 8, 8),
                       ForeColor = Color.FromArgb(255, 255, 255)
                   };
        }

        private void ApplyEnhancements()
        {
            AddItalicPrefetch();
            for (int i = 0; i < Lines.Count; i++)
            {
                MakeInvisibleTextBlack(i);
                PreventShadowClipping(i);
                HardenSpaces(i);
                LimitColors(i);
                i += ExpandLineForMultiShadows(i) - 1;
                i += ExpandLineForDarkText(i) - 1;
            }

            if (SamiTags)
            {
                foreach (Line line in Lines)
                {
                    AddSamiTags(line);
                }
            }

            ApplyManualLinePadding();
        }

        /// <summary>
        /// On PC, the first piece of italic text shows up with a noticeable delay: the background appears instantly,
        /// but during a fraction of a second after that, the text is either shown as non-italic or not shown at all.
        /// To work around this, we add an invisible italic subtitle at the start to make YouTube eagerly load
        /// whatever it normally loads lazily.
        /// </summary>
        private void AddItalicPrefetch()
        {
            if (!Lines.SelectMany(l => l.Sections).Any(s => s.Italic))
                return;

            Line italicLine =
                new(TimeUtil.RoundTimeToFrameCenter(TimeBase.AddMilliseconds(5000)), TimeUtil.RoundTimeToFrameCenter(TimeBase.AddMilliseconds(5100)))
                {
                    Position = new PointF(0, 0),
                    AnchorPoint = AnchorPoint.BottomRight
                };
            Section section =
                new(ZeroWidthSpace)
                {
                    ForeColor = Color.FromArgb(1, 255, 255, 255),
                    BackColor = Color.Empty,
                    Italic = true
                };
            italicLine.Sections.Add(section);
            Lines.Add(italicLine);
        }

        /// <summary>
        /// The Android app doesn't support text transparency, meaning invisible text would become visible there.
        /// Make such text black so it melts into the app's black, opaque background.
        /// </summary>
        private void MakeInvisibleTextBlack(int lineIndex)
        {
            foreach (Section section in Lines[lineIndex].Sections)
            {
                if (section.ForeColor.A == 0)
                    section.ForeColor = Color.FromArgb(0, 0, 0, 0);
            }
        }

        /// <summary>
        /// If a section has a shadow and doesn't have a space at the end (like in "This {\i1}word{\i0} is important"),
        /// the shadow will get cut off which doesn't look pretty. To fix this, steal the starting space of the next section
        /// (if available) so we get "This {\i1}word {\i0}is important", giving the shadow room to fall into.
        /// For RTL languages, we should steal the ending space of the preceding section instead.
        /// </summary>
        private void PreventShadowClipping(int lineIndex)
        {
            Line line = Lines[lineIndex];

            for (int i = 0; i < line.Sections.Count; i++)
            {
                Section currSection = line.Sections[i];
                if (currSection.RubyPart == RubyPart.Base)
                {
                    i += 3;
                    continue;
                }

                if (currSection.ShadowColors.Count == 0 || currSection.Underline)
                    continue;

                if (currSection.Text.Any(Util.CharacterRange.IsRightToLeft))
                {
                    if (currSection.Text.StartsWith(" ") || i == 0)
                        continue;

                    Section prevSection = line.Sections[i - 1];
                    if (prevSection.RubyPart == RubyPart.Parenthesis || !prevSection.Text.EndsWith(" "))
                        continue;

                    prevSection.Text = prevSection.Text.Substring(0, prevSection.Text.Length - 1);
                    currSection.Text = " " + currSection.Text;
                }
                else
                {
                    if (currSection.Text.EndsWith(" ") || i == line.Sections.Count - 1)
                        continue;

                    Section nextSection = line.Sections[i + 1];
                    if (nextSection.RubyPart == RubyPart.Base || !nextSection.Text.StartsWith(" "))
                        continue;

                    currSection.Text = currSection.Text + " ";
                    nextSection.Text = nextSection.Text.Substring(1);
                }
            }
        }

        /// <summary>
        /// Sequences of multiple spaces get collapsed into a single space in browsers -> replace by non-breaking spaces.
        /// (Useful for expanding the background box to cover up on-screen text)
        /// </summary>
        private void HardenSpaces(int lineIndex)
        {
            foreach (Section section in Lines[lineIndex].Sections)
            {
                section.Text = Regex.Replace(section.Text, @"  +", m => new string(' ', m.Value.Length));
            }
        }

        /// <summary>
        /// We should never use 255 for a foreground or background opacity. The reason is that if we do, the upload process
        /// will remove the attribute from the file. For such removed attributes, the player is free to use its own
        /// default settings... which may not match what we want. For example, if the background opacity is lost because
        /// we set it to 255, the PC player will use its default setting of 191. What's more, YouTube allows users to
        /// customize the default settings - in a small window that nobody knows about, with keyboard shortcuts that are
        /// easy to trigger by accident. The result is that some users accidentally configured a low, hard-to-read
        /// foreground opacity and don't know how to change it back.
        /// In addition, we need to avoid pure white (#FFFFFF) for the foreground color because, even though this will
        /// remain in the file after uploading (if the foreground opacity is &lt; 255), the Android app will still
        /// ignore it and use the foreground color of the preceding section.
        /// </summary>
        private void LimitColors(int lineIndex)
        {
            Line line = Lines[lineIndex];
            int numLayers = Math.Max(1, line.Sections.Max(s => s.ShadowColors.Count));
            foreach (Section section in line.Sections)
            {
                if ((section.ForeColor.ToArgb() & 0xFFFFFF) == 0xFFFFFF)
                    section.ForeColor = Color.FromArgb(section.ForeColor.A << 24 | 0xFEFEFE);

                if (section.ForeColor.A == 255)
                    section.ForeColor = ColorUtil.ChangeAlpha(section.ForeColor, 254);

                if (section.BackColor.A == 255)
                    section.BackColor = ColorUtil.ChangeAlpha(section.BackColor, 254);

                if (FadeShadowCutoff != null && section.ForeColor.A < FadeShadowCutoff.Value / 100f * 255)
                    section.ShadowColors.Clear();

                // Remove invisible shadows
                section.ShadowColors.RemoveAll((t, c) => c.A == 0);

                if (FadeShadowCutoff != null)
                    LetShadowsFollowText(section, numLayers);

                // YouTube doesn't have a shadow opacity attribute, so explicitly set the opacity to 254 to avoid creating
                // superfluous <pen>s later on (pens that only differ in shadow opacity). The exception is #222222 which
                // does support opacity, in a way.
                List<ShadowType> shadowTypesToChange = null;
                foreach (KeyValuePair<ShadowType, Color> shadowColor in section.ShadowColors)
                {
                    if (shadowColor.Value.A != 254 && ((shadowColor.Value.ToArgb() & 0xFFFFFF) != 0x222222 || shadowColor.Value.A != section.ForeColor.A))
                        (shadowTypesToChange ??= []).Add(shadowColor.Key);
                }

                if (shadowTypesToChange == null)
                    continue;

                foreach (ShadowType shadowType in shadowTypesToChange)
                {
                    section.ShadowColors[shadowType] = ColorUtil.ChangeAlpha(section.ShadowColors[shadowType], 254);
                }
            }
        }

        /// <summary>
        /// Used with <see cref="FadeShadowCutoff"/>. YouTube has no shadow opacity: a shadow with an "ec" color is
        /// opaque (but its color can change every frame), and a shadow without one is #222222 with the opacity of the text.
        /// A shadow that should be transparent (fade, \ytkt(Fade) karaoke, \t of alpha: its opacity is closer to that of
        /// the text than to opaque) is handled like this: the outline (Glow) goes from its own color to the text color
        /// while the text fades down to the cutoff; dark offset shadows become #222222 and follow the text, colored ones
        /// stay as they are (in the text color they'd become a light blur around the letters); below the cutoff, all
        /// shadows are removed and the text fades out alone.
        /// </summary>
        private void LetShadowsFollowText(Section section, int numLayers)
        {
            Color text = section.ForeColor;
            int textAlpha = text.A;

            // With N shadow types, the line is drawn N times, each copy with a fraction of the text opacity
            double copyAlpha = numLayers > 1 && textAlpha < 254 ? 255 * (1 - Math.Pow(1 - textAlpha / 255.0, 1.0 / numLayers)) : textAlpha;
            double cutoff = FadeShadowCutoff.Value / 100.0 * 255;

            foreach (KeyValuePair<ShadowType, Color> shadowColor in section.ShadowColors.ToList())
            {
                ShadowType type = shadowColor.Key;
                Color color = shadowColor.Value;
                if (color.A >= 254 || Math.Abs(color.A - textAlpha) >= Math.Abs(color.A - 254))
                    continue;

                if (textAlpha < cutoff || text.IsEmpty)
                {
                    section.ShadowColors.Remove(type);
                    continue;
                }

                if (type != ShadowType.Glow)
                {
                    if (IsNearAutoEdgeColor(color))
                        section.ShadowColors[type] = Color.FromArgb(textAlpha, 0x22, 0x22, 0x22);

                    continue;
                }

                // r = 1 for an opaque outline, 0 at the cutoff: the outline reaches the text color exactly at the cutoff.
                // The outline is opaque and drawn below the text. If it's darker than the text, it shows through the
                // still transparent text of each copy and the letters would flash dark for a frame: then r doesn't go
                // past what the text opacity of each copy allows. If it's lighter (black text with a colored outline),
                // it's what makes the text visible, so it keeps its own opacity.
                bool darkerOutline = GetLuminance(color) < GetLuminance(text);
                double r = ((darkerOutline ? Math.Min(color.A, copyAlpha) : color.A) - cutoff) / (254 - cutoff);
                r = Math.Max(0, Math.Min(1, r));
                int Mix(int from, int to) => (int)Math.Round(to + (from - to) * r, MidpointRounding.AwayFromZero);
                section.ShadowColors[type] = Color.FromArgb(254, Mix(color.R, text.R), Mix(color.G, text.G), Mix(color.B, text.B));
            }
        }

        private static double GetLuminance(Color color)
        {
            return 0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;
        }

        /// <summary>
        /// A black or dark gray shadow: replacing it by the automatic one (#222222) doesn't visibly change its color
        /// </summary>
        private static bool IsNearAutoEdgeColor(Color color)
        {
            return color.R <= 0x44 && color.G <= 0x44 && color.B <= 0x44;
        }

        /// <summary>
        /// Used with <see cref="FadeShadowCutoff"/>. The N copies of a line with N shadow types draw the text N times,
        /// so a text with opacity a shows up as 1 - (1 - a)^N. Give each copy the fraction that adds up to the requested
        /// opacity. The automatic shadow (#222222 without "ec") follows the text opacity, so it gets the same fraction.
        /// </summary>
        private static void SplitTextOpacity(Section section, int numLayers)
        {
            int alpha = section.ForeColor.A;
            if (alpha == 0 || alpha >= 254)
                return;

            int layerAlpha = Math.Max(1, (int)Math.Round(255 * (1 - Math.Pow(1 - alpha / 255.0, 1.0 / numLayers)), MidpointRounding.AwayFromZero));
            foreach (KeyValuePair<ShadowType, Color> shadowColor in section.ShadowColors.ToList())
            {
                if ((shadowColor.Value.ToArgb() & 0xFFFFFF) == 0x222222 && shadowColor.Value.A == alpha)
                    section.ShadowColors[shadowColor.Key] = ColorUtil.ChangeAlpha(shadowColor.Value, layerAlpha);
            }

            section.ForeColor = ColorUtil.ChangeAlpha(section.ForeColor, layerAlpha);
        }

        /// <summary>
        /// YTSubConverter supports multiple shadow types (and colors) on one subtitle by duplicating it as necessary
        /// </summary>
        private int ExpandLineForMultiShadows(int lineIndex)
        {
            Line line = Lines[lineIndex];
            int maxNumShadows = line.Sections.Max(s => s.ShadowColors.Count);
            if (maxNumShadows <= 1)
                return 1;

            List<List<ShadowType>> lineLayerShadowTypes = [];
            ShadowType[] orderedShadowTypes = [ShadowType.SoftShadow, ShadowType.HardShadow, ShadowType.Bevel, ShadowType.Glow];
            foreach (Section section in line.Sections)
            {
                List<ShadowType> sectionLayerShadowTypes = [];
                foreach (ShadowType shadowType in orderedShadowTypes)
                {
                    if (section.ShadowColors.ContainsKey(shadowType))
                        sectionLayerShadowTypes.Add(shadowType);
                }

                lineLayerShadowTypes.Add(sectionLayerShadowTypes);
            }

            Lines.RemoveAt(lineIndex);

            for (int layerIdx = 0; layerIdx < maxNumShadows; layerIdx++)
            {
                Line shadowLine = (Line)line.Clone();
                for (int sectionIdx = 0; sectionIdx < shadowLine.Sections.Count; sectionIdx++)
                {
                    Section section = shadowLine.Sections[sectionIdx];
                    List<ShadowType> sectionLayerShadowTypes = lineLayerShadowTypes[sectionIdx];

                    if (FadeShadowCutoff != null)
                        SplitTextOpacity(section, maxNumShadows);

                    if (layerIdx > 0)
                        section.BackColor = Color.Empty;

                    if (layerIdx < sectionLayerShadowTypes.Count)
                        section.ShadowColors.RemoveAll(t => t != sectionLayerShadowTypes[layerIdx]);
                    else
                        section.ShadowColors.Clear();
                }

                Lines.Insert(lineIndex + layerIdx, shadowLine);
            }

            return maxNumShadows;
        }

        /// <summary>
        /// The mobile apps have an unchangeable black background, meaning dark text is unreadable there.
        /// As a workaround, we overlap the dark subtitle with an invisible bright one: this way, we
        /// get the custom background and dark text on PC, and a black background and bright text
        /// on Android (because the Android app doesn't support transparency).
        /// Sadly, this trick doesn't work for iOS: that one supports (only) text transparency,
        /// meaning our bright yet invisible subtitle doesn't show up there.
        /// </summary>
        private int ExpandLineForDarkText(int lineIdx)
        {
            Line line = Lines[lineIdx];
            if (!line.AndroidDarkTextHackAllowed || !line.Sections.Any(s => s.ForeColor.A > 0 && ColorUtil.IsDark(s.ForeColor)))
                return 1;

            Line brightLine = (Line)line.Clone();
            foreach (Section section in brightLine.Sections)
            {
                if (section.ForeColor.A > 0 && ColorUtil.IsDark(section.ForeColor))
                    section.ForeColor = ColorUtil.Brighten(section.ForeColor);

                section.ForeColor = ColorUtil.ChangeAlpha(section.ForeColor, 0);
                section.BackColor = ColorUtil.ChangeAlpha(section.BackColor, 0);
                section.ShadowColors.Clear();
            }

            Lines.Insert(lineIdx + 1, brightLine);
            return 2;
        }

        /// <summary>
        /// YouTube's horizontal subtitle padding has several problems:
        /// - When a section starts or ends with a line break, the section before or after it loses its padding on one side.
        ///   (Originally this was especially visible with rounded corners getting cut off. After reporting it, the best
        ///   thing they could apparently do was to get rid of rounded corners entirely, which made the problem less
        ///   obvious but didn't actually fix it.)
        /// - It's not RTL-aware. Padding that's supposed to be on the outer sides ends up in the middle instead,
        ///   leaving the subtitle with not just cut-off ends but also unwanted gaps.
        /// What's more:
        /// - In order to work around YouTube's age-old multisection bug (see WriteLine())
        ///   we need to add a zero-width space, but doing so changes the line height on
        ///   some browsers/platforms/fonts. This means we need to make sure *every* line of text
        ///   has at least one zwsp, as otherwise, subtitles may visibly shift when transitioning
        ///   from multiple sections (with zwsp) to one section (without zwsp), such as at
        ///   the last syllable of a karaoke line.
        /// - In May 2020, YouTube introduced a bug that causes overlapping subtitles to flicker horribly
        ///   or not show up at all. The bug only affects lines with a single section,
        ///   and applying manual padding ensures we always have multiple.
        /// </summary>
        private void ApplyManualLinePadding()
        {
            foreach (Line line in Lines)
            {
                ApplyManualLinePadding(line);
                AvoidZeroDurationKaraoke(line);
            }
        }

        private void ApplyManualLinePadding(Line line)
        {
            if (line.VerticalTextType == VerticalTextType.Positioned)
                return;

            MoveLineBreaksToSeparateSections(line);

            // Use a (hopefully) unique color combination so the padding sections won't be merged with others during upload.
            // (This is important for working around the May 2020 bug described above)
            Section hiddenSectionTemplate =
                new()
                {
                    BackColor = Color.FromArgb(0, 130, 140, 150),
                    ForeColor = Color.FromArgb(0, 160, 170, 180)
                };

            int i = 0;
            while (i < line.Sections.Count)
            {
                Section section = line.Sections[i];
                int nextSectionIdx = i + (section.RubyPart == RubyPart.Base ? 4 : 1);

                hiddenSectionTemplate.Scale = section.Scale;

                if (section.Text.Contains("\r\n"))
                {
                    line.Sections[i] = CreatePaddingSection(hiddenSectionTemplate, section.Text, section.StartOffset);
                    i = nextSectionIdx;
                    continue;
                }

                if (i == 0 || line.Sections[i - 1].Text.EndsWith("\r\n"))
                {
                    line.Sections.Insert(i + 0, CreatePaddingSection(hiddenSectionTemplate, ZeroWidthSpace, section.StartOffset));
                    line.Sections.Insert(i + 1, CreatePaddingSection(section, PaddingSpace, section.StartOffset));
                    nextSectionIdx += 2;
                }

                if (nextSectionIdx == line.Sections.Count || line.Sections[nextSectionIdx].Text.StartsWith("\r\n"))
                {
                    line.Sections.Insert(nextSectionIdx + 0, CreatePaddingSection(section, PaddingSpace, section.StartOffset));
                    line.Sections.Insert(nextSectionIdx + 1, CreatePaddingSection(hiddenSectionTemplate, ZeroWidthSpace, section.StartOffset));
                    nextSectionIdx += 2;
                }

                i = nextSectionIdx;
            }

            static Section CreatePaddingSection(Section template, string text, TimeSpan startOffset)
            {
                Section paddingSection = (Section)template.Clone();
                paddingSection.Text = text;
                paddingSection.RubyPart = RubyPart.None;
                paddingSection.Underline = false;
                paddingSection.StartOffset = startOffset;
                return paddingSection;
            }
        }

        /// <summary>
        /// While YouTube's player supports zero-duration karaoke segments (where the next segment starts at
        /// the same time) just fine, the upload process breaks them, so give them a 1ms duration instead.
        /// </summary>
        private void AvoidZeroDurationKaraoke(Line line)
        {
            for (int i = 1; i < line.Sections.Count; i++)
            {
                Section prevSection = line.Sections[i - 1];
                Section section = line.Sections[i];
                if (section.StartOffset > TimeSpan.Zero && prevSection.StartOffset >= section.StartOffset)
                    section.StartOffset = prevSection.StartOffset + TimeSpan.FromMilliseconds(1);
            }
        }

        private void WriteHead(XmlWriter writer, Dictionary<Line, int> positions, Dictionary<Line, int> windowStyles, Dictionary<Section, int> pens)
        {
            writer.WriteStartElement("head");

            // The iOS app ignores the background color for the first pen and might have other,
            // similar bugs too, so we write a dummy (unused) item for each of the lists.
            WriteWindowPosition(writer, 0, new Line(TimeBase, TimeBase) { Position = new PointF() });
            foreach (KeyValuePair<Line, int> position in positions)
            {
                WriteWindowPosition(writer, position.Value, position.Key);
            }

            WriteWindowStyle(writer, 0, new Line(TimeBase, TimeBase));
            foreach (KeyValuePair<Line, int> windowStyle in windowStyles)
            {
                WriteWindowStyle(writer, windowStyle.Value, windowStyle.Key);
            }

            WritePen(writer, 0, new Section());
            foreach (KeyValuePair<Section, int> pen in pens)
            {
                WritePen(writer, pen.Value, pen.Key);
            }

            writer.WriteEndElement();
        }

        private void WriteWindowPosition(XmlWriter writer, int positionId, Line position)
        {
            PointF pixelPos = position.Position ?? GetDefaultPosition(position.AnchorPoint);
            Point youtubePos = GetYouTubePosition(pixelPos);

            writer.WriteStartElement("wp");
            writer.WriteAttributeString("id", positionId.ToString());
            writer.WriteAttributeString("ap", GetAnchorPointId(position.AnchorPoint).ToString());
            writer.WriteAttributeString("ah", youtubePos.X.ToString());
            writer.WriteAttributeString("av", youtubePos.Y.ToString());
            writer.WriteEndElement();
        }

        private void WriteWindowStyle(XmlWriter writer, int styleId, Line style)
        {
            writer.WriteStartElement("ws");
            writer.WriteAttributeString("id", styleId.ToString());
            writer.WriteAttributeString("ju", GetJustificationId(style.AnchorPoint).ToString());
            (int pd, int sd) = GetPrintAndScrollDirectionIds(style.HorizontalTextDirection, style.VerticalTextType);
            writer.WriteAttributeString("pd", pd.ToString());
            writer.WriteAttributeString("sd", sd.ToString());
            writer.WriteAttributeString("wfo", "0");
            writer.WriteEndElement();
        }

        private void WritePen(XmlWriter writer, int penId, Section format)
        {
            writer.WriteStartElement("pen");
            writer.WriteAttributeString("id", penId.ToString());

            int fontStyleId = GetFontStyleId(format.Font);
            if (fontStyleId != 0)
                writer.WriteAttributeString("fs", fontStyleId.ToString());
            
            writer.WriteAttributeString("sz", GetYouTubeFontScale(format.Scale).ToString());

            if (format.Offset != OffsetType.Regular)
                writer.WriteAttributeString("of", GetOffsetTypeId(format.Offset).ToString());

            if (format.Bold)
                writer.WriteAttributeString("b", "1");

            if (format.Italic)
                writer.WriteAttributeString("i", "1");

            if (format.Underline)
                writer.WriteAttributeString("u", "1");

            writer.WriteAttributeString("fc", ColorUtil.ToHtml(format.ForeColor.IsEmpty ? Color.Black : format.ForeColor));
            writer.WriteAttributeString("fo", format.ForeColor.A.ToString());

            if (format.BackColor.A > 0)
                writer.WriteAttributeString("bc", ColorUtil.ToHtml(format.BackColor));

            writer.WriteAttributeString("bo", format.BackColor.A.ToString());

            if (format.ShadowColors.Count > 0)
            {
                if (format.ShadowColors.Count > 1)
                    throw new NotSupportedException("YTT lines must be reduced to one shadow color before saving");

                KeyValuePair<ShadowType, Color> shadowColor = format.ShadowColors.First();
                if (shadowColor.Value.A > 0)
                {
                    writer.WriteAttributeString("et", GetEdgeTypeId(shadowColor.Key).ToString());

                    // YouTube's handling of shadow transparency is inconsistent: if you specify an "ec" attribute,
                    // the shadow is fully opaque, but if you don't (resulting in a default color of #222222),
                    // it follows the foreground transparency. Because of this, we only write the "ec" attribute
                    // (and lose transparency support) if we have to.
                    if ((shadowColor.Value.ToArgb() & 0xFFFFFF) != 0x222222 ||
                        shadowColor.Value.A != format.ForeColor.A)
                    {
                        writer.WriteAttributeString("ec", ColorUtil.ToHtml(shadowColor.Value));
                    }
                }
            }

            if (format.RubyPart != RubyPart.None)
                writer.WriteAttributeString("rb", GetRubyPartId(format.RubyPart).ToString());

            if (format.Packed)
                writer.WriteAttributeString("hg", "1");

            writer.WriteEndElement();
        }

        private void WriteBody(XmlWriter writer, Dictionary<Line, int> positions, Dictionary<Line, int> windowStyles, Dictionary<Section, int> pens)
        {
            writer.WriteStartElement("body");
            foreach (Line line in Lines)
            {
                WriteLine(writer, line, positions, windowStyles, pens);
            }
            writer.WriteEndElement();
        }

        private void WriteLine(XmlWriter writer, Line line, Dictionary<Line, int> positionIds, Dictionary<Line, int> windowStyleIds, Dictionary<Section, int> penIds)
        {
            if (line.Sections.Count == 0)
                return;

            int lineStartMs = (int)(line.Start - TimeBase).TotalMilliseconds;
            int lineDurationMs = (int)(line.End - line.Start).TotalMilliseconds;

            // If we start in negative time for whatever reason, set the starting time to 1ms and reduce the duration to compensate.
            // (The reason for using 1ms is that the Android app does not respect the positioning of, and sometimes does not display,
            // subtitles that start at 0ms)
            if (lineStartMs <= 0)
            {
                lineDurationMs -= -lineStartMs + 1;
                lineStartMs = 1;
            }

            if (lineDurationMs <= 0)
                return;

            writer.WriteStartElement("p");
            writer.WriteAttributeString("t", lineStartMs.ToString());
            writer.WriteAttributeString("d", lineDurationMs.ToString());
            if (line.Sections.Count == 1)
                writer.WriteAttributeString("p", penIds[line.Sections[0]].ToString());

            writer.WriteAttributeString("wp", positionIds[line].ToString());
            writer.WriteAttributeString("ws", windowStyleIds[line].ToString());

            if (line.Sections.Count == 1)
            {
                WriteSectionValue(writer, line.Sections[0]);
            }
            else
            {
                // The server will remove the "p" (pen ID) attribute of the first section unless the line has text that's not part of any section.
                // We use a zero-width space after the first section to avoid visual impact.
                int multiSectionWorkaroundIdx = line.Sections[0].RubyPart == RubyPart.None ? 0 : 3;

                // SAMI trick: an empty section at the start makes the browser ignore the SAMI tags in the text
                bool samiTags = _samiTagLines.Contains(line);
                if (samiTags)
                {
                    writer.WriteStartElement("s");
                    writer.WriteAttributeString("p", penIds[line.Sections[0]].ToString());
                    writer.WriteFullEndElement();
                }

                for (int i = 0; i < line.Sections.Count; i++)
                {
                    WriteSection(writer, line.Sections[i], penIds, samiTags);
                    if (i == multiSectionWorkaroundIdx)
                        writer.WriteValue(ZeroWidthSpace);
                }
            }

            writer.WriteEndElement();
        }

        private void WriteSection(XmlWriter writer, Section section, Dictionary<Section, int> penIds, bool fullEndElement = false)
        {
            writer.WriteStartElement("s");
            writer.WriteAttributeString("p", penIds[section].ToString());

            if (section.StartOffset > TimeSpan.Zero)
                writer.WriteAttributeString("t", ((int)section.StartOffset.TotalMilliseconds).ToString());

            WriteSectionValue(writer, section);
            if (fullEndElement)
                writer.WriteFullEndElement();
            else
                writer.WriteEndElement();
        }

        // SAMI trick (experimental, off by default), from https://github.com/arcusmaximus/YTSubConverter/issues/101.
        // The mobile app doesn't show the bold/underline of the pen (b="1"/u="1"), but it does interpret SAMI tags
        // written in the text (&lt;b&gt;), as it does for uploaded .srt files. In the browser they become tags too and
        // YouTube adds line breaks around them; an empty <s> at the start of the line makes the browser ignore them.
        // To keep them from showing up as text in the browser, they go in the parenthesis of a ruby group (hidden on PC):
        // base = ZWJ, parenthesis = the tags, ruby text empty, parenthesis empty. The mobile app has no ruby and shows
        // everything in sequence, so it reads the tags. On PC, the bold still comes from the pen.
        // Risks: the behavior on TV/consoles is unknown (the tags may show up as text), and YouTube may change this
        // and break subtitles that were already published.

        private static readonly (string Tag, Func<Section, bool> IsSet)[] SamiTagTypes =
            [
                ("b", s => s.Bold),
                ("i", s => s.Italic),
                ("u", s => s.Underline)
            ];

        /// <summary>
        /// Surrounds the sections that have bold/italic/underline in their pen with SAMI tags. An existing ruby group
        /// (base + 3) counts as one unit.
        /// </summary>
        private void AddSamiTags(Line line)
        {
            if (line.VerticalTextType == VerticalTextType.Positioned)
                return;

            if (!line.Sections.Any(s => SamiTagTypes.Any(t => t.IsSet(s))))
                return;

            List<Section> result = [];
            List<string> openTags = [];

            void ChangeTags(Section template, List<string> wantedTags)
            {
                int keep = 0;
                while (keep < openTags.Count && wantedTags.Contains(openTags[keep]))
                {
                    keep++;
                }

                StringBuilder tags = new();
                while (openTags.Count > keep)
                {
                    tags.Append($"</{openTags[openTags.Count - 1]}>");
                    openTags.RemoveAt(openTags.Count - 1);
                }

                foreach (string tag in wantedTags)
                {
                    if (openTags.Contains(tag))
                        continue;

                    tags.Append($"<{tag}>");
                    openTags.Add(tag);
                }

                if (tags.Length > 0)
                    result.AddRange(CreateSamiGroup(template, tags.ToString()));
            }

            int i = 0;
            Section last = line.Sections[0];
            while (i < line.Sections.Count)
            {
                Section section = line.Sections[i];
                int size = section.RubyPart == RubyPart.Base ? 4 : 1;
                ChangeTags(section, SamiTagTypes.Where(t => t.IsSet(section)).Select(t => t.Tag).ToList());
                result.AddRange(line.Sections.Skip(i).Take(size));
                last = section;
                i += size;
            }
            ChangeTags(last, []);

            line.Sections.Clear();
            line.Sections.AddRange(result);
            _samiTagLines.Add(line);
        }

        /// <summary>
        /// Ruby group (4 sections) that carries the tags in its parenthesis. The format is always the same (invisible)
        /// so the groups of the whole file only need 3 pens; only the karaoke timing comes from the neighboring section.
        /// </summary>
        private static IEnumerable<Section> CreateSamiGroup(Section template, string tags)
        {
            Section Create(string text, RubyPart rubyPart)
            {
                return new Section(text)
                       {
                           ForeColor = Color.FromArgb(0, 0, 0, 0),
                           BackColor = Color.Empty,
                           RubyPart = rubyPart,
                           StartOffset = template.StartOffset
                       };
            }

            yield return Create(ZeroWidthJoiner, RubyPart.Base);
            yield return Create(tags, RubyPart.Parenthesis);
            yield return Create("", RubyPart.TextBefore);
            yield return Create("", RubyPart.Parenthesis);
        }

        /// <summary>
        /// Removes the groups of the SAMI trick when reading (the bold/underline is still in the pen)
        /// </summary>
        private static void RemoveSamiTags(Line line)
        {
            List<Section> sections = line.Sections;
            bool found = false;
            for (int i = 0; i + 3 < sections.Count; i++)
            {
                if (sections[i].RubyPart == RubyPart.Base && sections[i].Text == ZeroWidthJoiner &&
                    sections[i + 1].RubyPart == RubyPart.Parenthesis && Regex.IsMatch(sections[i + 1].Text, @"^(?:</?[biu]>)+$") &&
                    sections[i + 2].Text == "" &&
                    sections[i + 3].RubyPart == RubyPart.Parenthesis && sections[i + 3].Text == "")
                {
                    sections.RemoveRange(i, 4);
                    found = true;
                    i--;
                }
            }

            if (found && sections.Count > 1 && sections[0].Text == "")
                sections.RemoveAt(0);
        }

        private void WriteSectionValue(XmlWriter writer, Section section)
        {
            writer.WriteValue(section.Text);
        }

        // YouTube decided to be helpful by moving your subtitles slightly towards the center so they'll never sit at the video's edge.
        // However, it doesn't just impose a cap on each coordinate - it moves your sub regardless of where it is. For example,
        // you don't just get your X = 0% changed to a 2%, but also your 10% to an 11.6%.
        // We counteract this cleverness so our subs actually get displayed where we said they should be.
        // (Or at least as close as possible because, unlike the player, the upload doesn't allow floating point coordinates for whatever reason)
        private Point GetYouTubePosition(Line line)
        {
            return GetYouTubePosition(line.Position ?? GetDefaultPosition(line.AnchorPoint));
        }

        private Point GetYouTubePosition(PointF pixelPos)
        {
            return new Point(
                GetYouTubeCoord(pixelPos.X, VideoDimensions.Width),
                GetYouTubeCoord(pixelPos.Y, VideoDimensions.Height)
            );
        }

        private static int GetYouTubeCoord(float pixelCoord, float maxValue)
        {
            float percentage = pixelCoord / maxValue * 100;
            percentage = (percentage - 2) / 0.96f;
            percentage = Math.Max(percentage, 0);
            percentage = Math.Min(percentage, 100);
            return (int)Math.Round(percentage);
        }

        private PointF GetPixelPosition(Point youtubePos)
        {
            return new PointF(
                GetPixelCoord(youtubePos.X, VideoDimensions.Width),
                GetPixelCoord(youtubePos.Y, VideoDimensions.Height)
            );
        }

        private static float GetPixelCoord(int youtubeCoord, float maxValue)
        {
            return (2 + youtubeCoord * 0.96f) / 100 * maxValue;
        }

        // Similar to positions, YouTube refuses to simply take the specified font scale percentage and apply it.
        // Instead, they do realScale = 1 + (yttScale - 1) / 4, meaning that specifying a 200% scale
        // results in only 125% and that you can't go lower than an actual scale of 75% (yttScale = 0).
        // Maybe they do this to allow for more granularity? But then why not simply allow floating point numbers? Who knows...
        private static float GetRealFontScale(int yttScale)
        {
            float realScale = 1 + ((yttScale / 100f) - 1) / 4;
            return realScale;
        }

        internal static int GetYouTubeFontScale(float realScale)
        {
            float yttScale = Math.Max(1 + (realScale - 1) * 4, 0);
            return (int)Math.Round(yttScale * 100);
        }

        private static T GetItemAtIndexSafe<T>(IList<T> list, int? index)
        {
            return index != null && index >= 0 && index < list.Count ? list[index.Value] : default;
        }

        private static void SetItemAtIndexSafe<T>(IList<T> list, (int, T) item)
        {
            while (list.Count <= item.Item1)
            {
                list.Add(default);
            }
            list[item.Item1] = item.Item2;
        }

        private static int GetAnchorPointId(AnchorPoint anchorPoint)
        {
            return anchorPoint switch
                   {
                       AnchorPoint.TopLeft => 0,
                       AnchorPoint.TopCenter => 1,
                       AnchorPoint.TopRight => 2,
                       AnchorPoint.MiddleLeft => 3,
                       AnchorPoint.Center => 4,
                       AnchorPoint.MiddleRight => 5,
                       AnchorPoint.BottomLeft => 6,
                       AnchorPoint.BottomCenter => 7,
                       AnchorPoint.BottomRight => 8,
                       _ => throw new ArgumentOutOfRangeException()
                   };
        }

        private static AnchorPoint GetAnchorPoint(int id)
        {
            return id switch
                   {
                       0 => AnchorPoint.TopLeft,
                       1 => AnchorPoint.TopCenter,
                       2 => AnchorPoint.TopRight,
                       3 => AnchorPoint.MiddleLeft,
                       4 => AnchorPoint.Center,
                       5 => AnchorPoint.MiddleRight,
                       6 => AnchorPoint.BottomLeft,
                       7 => AnchorPoint.BottomCenter,
                       8 => AnchorPoint.BottomRight,
                       _ => throw new ArgumentOutOfRangeException()
                   };
        }

        private static int GetJustificationId(AnchorPoint anchorPoint)
        {
            switch (anchorPoint)
            {
                case AnchorPoint.TopLeft:
                case AnchorPoint.MiddleLeft:
                case AnchorPoint.BottomLeft:
                    return 0;

                case AnchorPoint.TopCenter:
                case AnchorPoint.Center:
                case AnchorPoint.BottomCenter:
                    return 2;

                case AnchorPoint.TopRight:
                case AnchorPoint.MiddleRight:
                case AnchorPoint.BottomRight:
                    return 1;

                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        private static (int, int) GetPrintAndScrollDirectionIds(HorizontalTextDirection hor, VerticalTextType ver)
        {
            return ver switch
                   {
                       VerticalTextType.Positioned => (2, hor == HorizontalTextDirection.RightToLeft ? 0 : 1),
                       VerticalTextType.Rotated => (3, hor == HorizontalTextDirection.LeftToRight ? 0 : 1),
                       _ => (hor == HorizontalTextDirection.LeftToRight ? 0 : 1, 0)
                   };
        }

        private static (HorizontalTextDirection, VerticalTextType) GetTextDirections(int printDirectionId, int scrollDirectionId)
        {
            return printDirectionId switch
                   {
                       1 => (HorizontalTextDirection.RightToLeft, VerticalTextType.None),
                       2 => (scrollDirectionId == 0 ? HorizontalTextDirection.RightToLeft : HorizontalTextDirection.LeftToRight, VerticalTextType.Positioned),
                       3 => (scrollDirectionId == 0 ? HorizontalTextDirection.LeftToRight : HorizontalTextDirection.RightToLeft, VerticalTextType.Rotated),
                       _ => (HorizontalTextDirection.LeftToRight, VerticalTextType.None)
                   };
        }

        private static int GetEdgeTypeId(ShadowType type)
        {
            return type switch
                   {
                       ShadowType.HardShadow => 1,
                       ShadowType.Bevel => 2,
                       ShadowType.Glow => 3,
                       ShadowType.SoftShadow => 4,
                       _ => throw new ArgumentOutOfRangeException()
                   };
        }

        private static ShadowType GetEdgeType(int id)
        {
            return id switch
                   {
                       1 => ShadowType.HardShadow,
                       2 => ShadowType.Bevel,
                       3 => ShadowType.Glow,
                       4 => ShadowType.SoftShadow,
                       _ => throw new ArgumentOutOfRangeException()
                   };
        }

        private static int GetOffsetTypeId(OffsetType type)
        {
            return type switch
                   {
                       OffsetType.Subscript => 0,
                       OffsetType.Regular => 1,
                       OffsetType.Superscript => 2,
                       _ => throw new ArgumentOutOfRangeException()
                   };
        }

        private static OffsetType GetOffsetType(int id)
        {
            return id switch
                   {
                       0 => OffsetType.Subscript,
                       1 => OffsetType.Regular,
                       2 => OffsetType.Superscript,
                       _ => throw new ArgumentOutOfRangeException()
                   };
        }

        private static int GetRubyPartId(RubyPart part)
        {
            return part switch
                   {
                       RubyPart.None => 0,
                       RubyPart.Base => 1,
                       RubyPart.Parenthesis => 2,
                       RubyPart.TextBefore => 4,
                       RubyPart.TextAfter => 5,
                       _ => throw new ArgumentOutOfRangeException()
                   };
        }

        private static RubyPart GetRubyPart(int id)
        {
            return id switch
                   {
                       1 => RubyPart.Base,
                       2 => RubyPart.Parenthesis,
                       4 => RubyPart.TextBefore,
                       5 => RubyPart.TextAfter,
                       _ => RubyPart.None
                   };
        }

        internal static int GetFontStyleId(string font)
        {
            switch (font?.ToLower())
            {
                case "courier new":
                case "courier":
                case "nimbus mono l":
                case "cutive mono":
                    return 1;

                case "times new roman":
                case "times":
                case "georgia":
                case "cambria":
                case "pt serif caption":
                    return 2;

                case "deja vu sans mono":       // Support the incorrect font name from YouTube's captions.js,
                case "dejavu sans mono":        // as well as the correct name
                case "lucida console":
                case "monaco":
                case "consolas":
                case "pt mono":
                    return 3;

                case "comic sans ms":
                case "impact":
                case "handlee":
                    return 5;

                case "monotype corsiva":
                case "urw chancery l":
                case "apple chancery":
                case "dancing script":
                    return 6;

                case "carrois gothic sc":
                    return 7;

                default:
                    return 0;
            }
        }

        private static string GetFontName(int fontStyleId)
        {
            return fontStyleId switch
                   {
                       1 => "Courier New",
                       2 => "Times New Roman",
                       3 => "Lucida Console",       // Because of the incorrect "Deja Vu Sans Mono" font name in YouTube's captions.js, browsers fall back to this second option
                       5 => "Comic Sans Ms",
                       6 => "Monotype Corsiva",
                       7 => "Carrois Gothic Sc",
                       _ => "Roboto"
                   };
        }

        private class LinePositionComparer : IEqualityComparer<Line>
        {
            private readonly YttDocument _doc;

            public LinePositionComparer(YttDocument doc)
            {
                _doc = doc;
            }

            public bool Equals(Line x, Line y)
            {
                return x.AnchorPoint == y.AnchorPoint &&
                       _doc.GetYouTubePosition(x) == _doc.GetYouTubePosition(y);
            }

            public int GetHashCode(Line line)
            {
                return line.AnchorPoint.GetHashCode() ^
                       _doc.GetYouTubePosition(line).GetHashCode();
            }
        }

        private class LineAlignmentComparer : IEqualityComparer<Line>
        {
            public bool Equals(Line x, Line y)
            {
                return GetJustificationId(x.AnchorPoint) == GetJustificationId(y.AnchorPoint) &&
                       x.HorizontalTextDirection == y.HorizontalTextDirection &&
                       x.VerticalTextType == y.VerticalTextType;
            }

            public int GetHashCode(Line line)
            {
                return GetJustificationId(line.AnchorPoint) ^
                       line.HorizontalTextDirection.GetHashCode() ^
                       line.VerticalTextType.GetHashCode();
            }
        }

        private class NormalizedSectionFormatComparer : SectionFormatComparer
        {
            protected override string NormalizeFont(string font)
            {
                return GetFontName(GetFontStyleId(font));
            }

            protected override float NormalizeScale(float scale)
            {
                return GetRealFontScale(GetYouTubeFontScale(scale));
            }
        }
    }
}
