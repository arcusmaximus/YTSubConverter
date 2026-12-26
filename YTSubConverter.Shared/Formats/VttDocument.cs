using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using YTSubConverter.Shared.Util;

namespace YTSubConverter.Shared.Formats
{
    /// <summary>
    /// WebVTT (.vtt), the subtitle format of browsers (&lt;track&gt;). YouTube also serves subtitles in it
    /// (/api/timedtext?fmt=vtt). YouTube's VTT keeps the colors (c.colorRRGGBB classes with ::cue in the "Style:" header),
    /// bold/italic/underline and an approximate position, and drops the opacity, shadows, size and font. The invisible
    /// tricks of the .ytt writer stay in the text (padding spaces between zwsp's).
    ///
    /// Reading: as with json3, the VTT is translated to srv3 and read by the .ytt reader, which already undoes the tricks
    /// of the writer.
    ///   - styles: STYLE blocks (and YouTube's "Style: … ##" header) with ::cue, ::cue(.class), ::cue(c.class), ::cue(b),
    ///     ::cue(#id) and ::cue(v[voice="Name"]); color/background-color (with transparency), opacity,
    ///     font-weight/font-style/text-decoration, font-family, font-size (relative) and text-shadow (outline and shadows);
    ///   - classes without a rule: the default WebVTT colors (.yellow, .bg_blue…) and YouTube's (.colorRRGGBB);
    ///   - text tags: &lt;c&gt;, &lt;b&gt;, &lt;i&gt;, &lt;u&gt;, &lt;v&gt;, &lt;lang&gt;, &lt;ruby&gt;/&lt;rt&gt; and timestamps
    ///     &lt;00:01.500&gt; (karaoke), plus entities;
    ///   - cue settings: line, position, align and region -> position and anchor;
    ///   - VTT made by YouTube from a YTSubConverter .ytt (padding between zwsp's): the #A0AAB4 zwsp and black text become
    ///     invisible again (YouTube loses the opacity), without the background box;
    ///   - cues identical to the previous one (one copy per shadow layer) are dropped.
    ///
    /// Writing: a STYLE block (one ::cue(.sN) class per combination of color, background, font, size and shadow),
    /// &lt;b&gt;/&lt;i&gt;/&lt;u&gt;, position with line/position/align, ruby as &lt;ruby&gt;&lt;rt&gt; and karaoke timestamps.
    /// </summary>
    public class VttDocument : SubtitleDocument
    {
        private const string YtscPadding = "\x200B \x200B";
        private const string YtscHiddenColor = "#A0AAB4";

        /// <summary>
        /// Height of a subtitle line in the VTT, in percent of the screen
        /// </summary>
        private const double LineHeightPercent = 5.33;

        private static readonly Dictionary<string, int[]> NamedColors =
            new()
            {
                { "transparent", [0, 0, 0, 0] },
                { "black", [0, 0, 0, 255] },
                { "silver", [192, 192, 192, 255] },
                { "gray", [128, 128, 128, 255] },
                { "grey", [128, 128, 128, 255] },
                { "white", [255, 255, 255, 255] },
                { "maroon", [128, 0, 0, 255] },
                { "red", [255, 0, 0, 255] },
                { "purple", [128, 0, 128, 255] },
                { "fuchsia", [255, 0, 255, 255] },
                { "magenta", [255, 0, 255, 255] },
                { "green", [0, 128, 0, 255] },
                { "lime", [0, 255, 0, 255] },
                { "olive", [128, 128, 0, 255] },
                { "yellow", [255, 255, 0, 255] },
                { "navy", [0, 0, 128, 255] },
                { "blue", [0, 0, 255, 255] },
                { "teal", [0, 128, 128, 255] },
                { "aqua", [0, 255, 255, 255] },
                { "cyan", [0, 255, 255, 255] },
                { "orange", [255, 165, 0, 255] },
                { "pink", [255, 192, 203, 255] }
            };

        /// <summary>
        /// Default WebVTT color classes (valid without a rule in STYLE)
        /// </summary>
        private static readonly string[] DefaultClassColors = ["white", "lime", "cyan", "red", "yellow", "magenta", "blue", "black"];

        private static readonly Dictionary<string, int> GenericFonts =
            new()
            {
                { "monospace", 3 },
                { "serif", 2 },
                { "sans-serif", 4 },
                { "cursive", 6 },
                { "fantasy", 5 },
                { "system-ui", 4 }
            };

        public VttDocument()
        {
        }

        public VttDocument(SubtitleDocument doc)
            : base(doc)
        {
            if (doc is VttDocument vttDoc)
                Language = vttDoc.Language;
        }

        public VttDocument(string filePath)
        {
            Load(File.ReadAllText(filePath));
        }

        public VttDocument(TextReader reader)
        {
            Load(reader.ReadToEnd());
        }

        /// <summary>
        /// Language from the header (Language:) of the file that was read
        /// </summary>
        public string Language
        {
            get;
            set;
        }

        /// <summary>
        /// Whether the text looks like WebVTT (starts with "WEBVTT", followed by a space, tab, line break or the end)
        /// </summary>
        public static bool LooksLikeVtt(string text)
        {
            return Regex.IsMatch(text, @"^﻿?WEBVTT(?:[ \t]|\r?\n|\r|$)");
        }

        private void Load(string text)
        {
            string srv3 = ToSrv3(text, out string language);
            YttDocument yttDoc = new(new StringReader(srv3));
            VideoDimensions = yttDoc.VideoDimensions;
            Lines.AddRange(yttDoc.Lines);
            Language = language;
        }

        #region Reading

        private class CueStyle
        {
            public int[] Color;
            public int[] Background;
            public double? Opacity;
            public bool Bold;
            public bool Italic;
            public bool Underline;
            public string FontFamily;
            public double? FontSize;
            public ShadowType? ShadowType;
            public int[] ShadowColor;
            public int Ruby;

            public CueStyle Clone()
            {
                return (CueStyle)MemberwiseClone();
            }
        }

        private class CssSelector
        {
            public bool All;
            public string Tag;
            public List<string> Classes = [];
            public string Id;
            public string Voice;
        }

        private class CssRule
        {
            public List<CssSelector> Selectors;
            public List<KeyValuePair<string, string>> Declarations;
        }

        private class CueElement
        {
            public string Tag;
            public List<string> Classes;
            public string Annotation;
        }

        private class Cue
        {
            public string Id;
            public double Start;
            public double End;
            public Dictionary<string, string> Settings;
            public string Payload;
        }

        private class Segment
        {
            public string Text;
            public CueStyle Style;
            public double Offset;
            public int Ruby;
            public int Pen;
        }

        private class ReadContext
        {
            public List<CssRule> Rules;
            public bool YouTube;
            public bool HiddenBlack;
        }

        private class KeyedList
        {
            private readonly Dictionary<string, int> _ids = new();

            public List<string> Items { get; } = [];

            public int IdOf(string key)
            {
                if (!_ids.TryGetValue(key, out int id))
                {
                    id = Items.Count;
                    Items.Add(key);
                    _ids.Add(key, id);
                }
                return id;
            }
        }

        /// <summary>
        /// Converts a WebVTT file to the equivalent srv3 XML
        /// </summary>
        public static string ToSrv3(string text, out string language)
        {
            string src = Regex.Replace(text.TrimStart('﻿'), @"\r\n?", "\n");
            if (!LooksLikeVtt(src))
                throw new InvalidDataException("The file doesn't start with WEBVTT");

            string[] lines = src.Split('\n');

            // Header: until the first empty line. YouTube adds "Kind:", "Language:" and the CSS between "Style:" and "##".
            int i = 1;
            language = "";
            bool youtube = false;
            List<string> css = [];
            bool inHeaderStyle = false;
            for (; i < lines.Length && lines[i].Trim() != ""; i++)
            {
                string l = lines[i];
                if (inHeaderStyle)
                {
                    if (l.Trim() == "##")
                        inHeaderStyle = false;
                    else
                        css.Add(l);

                    continue;
                }

                Match m = Regex.Match(l, @"^([A-Za-z-]+):\s*(.*)$");
                if (!m.Success)
                    continue;

                string key = m.Groups[1].Value.ToLowerInvariant();
                if (key == "language")
                    language = m.Groups[2].Value.Trim();

                // "Kind:" comes from YouTube's VTT: .ytt coordinates directly
                if (key == "kind")
                    youtube = true;

                if (key == "style")
                    inHeaderStyle = true;
            }

            // Blocks separated by empty lines: STYLE, REGION, NOTE or cues
            Dictionary<string, Dictionary<string, string>> regions = new();
            List<Cue> cues = [];
            List<List<string>> blocks = [];
            List<string> current = [];
            for (; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "")
                {
                    if (current.Count > 0)
                        blocks.Add(current);

                    current = [];
                }
                else
                {
                    current.Add(lines[i]);
                }
            }

            if (current.Count > 0)
                blocks.Add(current);

            foreach (List<string> block in blocks)
            {
                string first = block[0];
                int timingIdx = block.FindIndex(l => l.Contains("-->"));
                if (timingIdx < 0 || timingIdx > 1)
                {
                    if (Regex.IsMatch(first, @"^STYLE\s*$"))
                    {
                        css.AddRange(block.Skip(1));
                    }
                    else if (Regex.IsMatch(first, @"^REGION\s*$"))
                    {
                        Dictionary<string, string> region = ParseRegion(string.Join(" ", block.Skip(1)));
                        if (region.TryGetValue("id", out string id))
                            regions[id] = region;
                    }
                    continue;
                }

                if (Regex.IsMatch(first, @"^NOTE(\s|$)"))
                    continue;

                Cue cue = ParseTimingLine(block[timingIdx]);
                if (cue == null)
                    continue;

                cue.Id = timingIdx == 1 ? first.Trim() : "";
                cue.Payload = string.Join("\n", block.Skip(timingIdx + 1));
                cues.Add(cue);
            }

            ReadContext context =
                new ReadContext
                {
                    Rules = ParseCss(string.Join("\n", css)),
                    YouTube = youtube,

                    // VTT that YouTube made from a YTSubConverter .ytt: the writer's padding between zwsp's. YouTube drops the
                    // opacity, and the invisible text of the writer (zwsp #A0AAB4, black letters with fo=0) would become visible.
                    HiddenBlack = src.Contains(YtscPadding)
                };

            KeyedList pens = new();
            KeyedList positions = new();
            StringBuilder body = new();
            string prevKey = null;
            foreach (Cue cue in cues)
            {
                if (!(cue.End > cue.Start))
                    continue;

                List<Segment> segments = ParseCueText(context, cue);
                foreach (Segment segment in segments)
                {
                    CueStyle style = segment.Style;
                    if (segment.Ruby != 0)
                    {
                        style = style.Clone();
                        style.Ruby = segment.Ruby;
                    }
                    segment.Pen = pens.IdOf(GetPenAttributes(context, style));
                }

                string wp = GetWindowPosition(context, cue.Settings, regions);
                int? wpId = wp != null ? positions.IdOf(wp) : null;

                // Identical consecutive copies (one per shadow layer of the .ytt) would only add opacity
                string key = $"{cue.Start}|{cue.End}|{wpId}|" + string.Join("|", segments.Select(s => $"{s.Text}\u0001{s.Pen}\u0001{s.Offset}"));
                if (key == prevKey)
                    continue;

                prevKey = key;

                long t = (long)Math.Round(cue.Start, MidpointRounding.AwayFromZero);
                long d = (long)Math.Round(cue.End, MidpointRounding.AwayFromZero) - t;
                body.Append($@"<p t=""{t}"" d=""{d}""");
                if (wpId != null)
                    body.Append($@" wp=""{wpId}""");

                body.Append('>');
                foreach (Segment segment in segments)
                {
                    body.Append($@"<s p=""{segment.Pen}""");
                    if (segment.Offset > 0)
                        body.Append($@" t=""{(long)Math.Round(segment.Offset, MidpointRounding.AwayFromZero)}""");

                    body.Append('>');
                    body.Append(Json3Document.EscapeXml(segment.Text).Replace("\"", "&quot;"));
                    body.Append("</s>");
                }
                body.Append("</p>");
            }

            StringBuilder xml = new();
            xml.Append(@"<?xml version=""1.0"" encoding=""utf-8""?><timedtext format=""3""><head>");
            for (int id = 0; id < pens.Items.Count; id++)
            {
                xml.Append($@"<pen id=""{id}""{pens.Items[id]}/>");
            }

            for (int id = 0; id < positions.Items.Count; id++)
            {
                xml.Append($@"<wp id=""{id}""{positions.Items[id]}/>");
            }

            xml.Append("</head><body>");
            xml.Append(body);
            xml.Append("</body></timedtext>");
            return xml.ToString();
        }

        /// <summary>
        /// VTT timestamp ("01:02.500" or "1:01:02.500", comma also accepted) in ms, or null
        /// </summary>
        private static double? ParseVttTime(string value)
        {
            Match m = Regex.Match(value.Trim(), @"^(?:(\d+):)?(\d{1,2}):(\d{1,2})(?:[.,](\d+))?$");
            if (!m.Success)
                return null;

            double fraction = m.Groups[4].Success ? double.Parse("0." + m.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
            double hours = m.Groups[1].Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            double seconds = (hours * 60 + int.Parse(m.Groups[2].Value)) * 60 + int.Parse(m.Groups[3].Value) + fraction;
            return Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        }

        private static Cue ParseTimingLine(string line)
        {
            Match m = Regex.Match(line, @"^\s*(\S+)\s+-->\s+(\S+)(.*)$");
            if (!m.Success)
                return null;

            double? start = ParseVttTime(m.Groups[1].Value);
            double? end = ParseVttTime(m.Groups[2].Value);
            if (start == null || end == null)
                return null;

            Dictionary<string, string> settings = new();
            foreach (string token in Regex.Split(m.Groups[3].Value.Trim(), @"\s+").Where(t => t.Length > 0))
            {
                int colon = token.IndexOf(':');
                if (colon > 0)
                    settings[token.Substring(0, colon).ToLowerInvariant()] = token.Substring(colon + 1);
            }

            return new Cue { Start = start.Value, End = end.Value, Settings = settings };
        }

        private static Dictionary<string, string> ParseRegion(string text)
        {
            Dictionary<string, string> region = new();
            foreach (string token in Regex.Split(text, @"\s+"))
            {
                Match m = Regex.Match(token, @"^(id|width|lines|regionanchor|viewportanchor|scroll)[:=](.+)$", RegexOptions.IgnoreCase);
                if (m.Success)
                    region[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Value;
            }
            return region;
        }

        /// <summary>
        /// ::cue rules of the CSS. A selector without parentheses (::cue) applies to the whole cue.
        /// </summary>
        private static List<CssRule> ParseCss(string text)
        {
            List<CssRule> rules = [];
            string clean = Regex.Replace(text, @"/\*[\s\S]*?\*/", "");
            foreach (Match m in Regex.Matches(clean, @"([^{}]+)\{([^}]*)\}"))
            {
                List<KeyValuePair<string, string>> declarations = [];
                foreach (string declaration in m.Groups[2].Value.Split(';'))
                {
                    int colon = declaration.IndexOf(':');
                    if (colon < 0)
                        continue;

                    string property = declaration.Substring(0, colon).Trim().ToLowerInvariant();
                    string value = Regex.Replace(declaration.Substring(colon + 1), "!important", "", RegexOptions.IgnoreCase).Trim();
                    if (property.Length > 0 && value.Length > 0)
                        declarations.Add(new KeyValuePair<string, string>(property, value));
                }

                List<CssSelector> selectors = [];
                foreach (string raw in m.Groups[1].Value.Split(','))
                {
                    Match cue = Regex.Match(raw.Trim(), @"^::cue(?:\((.*)\))?$");
                    if (!cue.Success)
                        continue;

                    selectors.Add(ParseSelector(cue.Groups[1].Success ? cue.Groups[1].Value : null));
                }

                if (selectors.Count > 0)
                    rules.Add(new CssRule { Selectors = selectors, Declarations = declarations });
            }
            return rules;
        }

        private static CssSelector ParseSelector(string inner)
        {
            CssSelector selector = new() { All = string.IsNullOrWhiteSpace(inner) };
            if (selector.All)
                return selector;

            string s = inner.Trim();
            Match voice = Regex.Match(s, @"\[voice\s*=\s*[""']?([^""'\]]*)[""']?\]");
            if (voice.Success)
            {
                selector.Voice = voice.Groups[1].Value;
                s = s.Replace(voice.Value, "");
            }

            Match id = Regex.Match(s, @"#([\w-]+)");
            if (id.Success)
            {
                selector.Id = id.Groups[1].Value;
                s = s.Replace(id.Value, "");
            }

            Match tag = Regex.Match(s, @"^([a-z]+)", RegexOptions.IgnoreCase);
            if (tag.Success)
                selector.Tag = tag.Groups[1].Value.ToLowerInvariant();

            selector.Classes = Regex.Matches(s, @"\.([\w-]+)").Cast<Match>().Select(c => c.Groups[1].Value).ToList();
            return selector;
        }

        private static bool SelectorMatches(CssSelector selector, CueElement elem, string cueId)
        {
            if (selector.All)
                return elem == null;

            if (elem == null)
            {
                // ::cue(#id) applies to the whole cue
                return selector.Id != null && selector.Id == cueId && selector.Tag == null && selector.Classes.Count == 0 && selector.Voice == null;
            }

            if (selector.Id != null)
                return false;

            if (selector.Tag != null && selector.Tag != elem.Tag)
                return false;

            if (selector.Voice != null && !(elem.Tag == "v" && elem.Annotation == selector.Voice))
                return false;

            return selector.Classes.All(c => elem.Classes.Contains(c));
        }

        private static void ApplyDeclarations(CueStyle style, List<KeyValuePair<string, string>> declarations)
        {
            foreach (KeyValuePair<string, string> declaration in declarations)
            {
                string value = declaration.Value;
                switch (declaration.Key)
                {
                    case "color":
                    {
                        int[] color = ParseCssColor(value);
                        if (color != null)
                            style.Color = color;

                        break;
                    }

                    case "background":
                    case "background-color":
                    {
                        string colorToken = Regex.Split(value, @"\s+(?![^(]*\))").FirstOrDefault(t => ParseCssColor(t) != null) ?? value;
                        int[] color = ParseCssColor(colorToken);
                        if (color != null)
                            style.Background = color;

                        break;
                    }

                    case "opacity":
                    {
                        Match n = Regex.Match(value, @"^([\d.]+)(%)?$");
                        if (n.Success && double.TryParse(n.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double opacity))
                            style.Opacity = (style.Opacity ?? 1) * Math.Min(Math.Max(opacity / (n.Groups[2].Success ? 100 : 1), 0), 1);

                        break;
                    }

                    case "font-weight":
                        style.Bold = Regex.IsMatch(value, @"^(bold|bolder|[6-9]00)$");
                        break;

                    case "font-style":
                        style.Italic = Regex.IsMatch(value, @"^(italic|oblique)");
                        break;

                    case "text-decoration":
                    case "text-decoration-line":
                        style.Underline = value.Contains("underline");
                        break;

                    case "font-family":
                        style.FontFamily = value;
                        break;

                    case "font-variant":
                        if (value.Contains("small-caps"))
                            style.FontFamily = "small-caps";

                        break;

                    case "font-size":
                    {
                        double? scale = ParseFontSize(value);
                        if (scale != null)
                            style.FontSize = scale;

                        break;
                    }

                    case "text-shadow":
                        (style.ShadowType, style.ShadowColor) = ParseTextShadow(value);
                        break;

                    case "-webkit-text-stroke":
                    {
                        int[] color = Regex.Split(value, @"\s+").Select(ParseCssColor).FirstOrDefault(c => c != null);
                        if (color != null)
                        {
                            style.ShadowType = ShadowType.Glow;
                            style.ShadowColor = color;
                        }
                        break;
                    }

                    case "visibility":
                        if (value == "hidden")
                            style.Opacity = 0;

                        break;
                }
            }
        }

        /// <summary>
        /// font-size relative to the default (120%, 1.2em; vh and px by the default VTT size, 5vh on a 720 screen)
        /// </summary>
        private static double? ParseFontSize(string value)
        {
            Match m = Regex.Match(value.Trim(), @"^([\d.]+)(%|em|rem|vh|px)?$");
            if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n))
                return null;

            return m.Groups[2].Value switch
                   {
                       "%" => n / 100,
                       "em" or "rem" => n,
                       "vh" => n / 5,
                       "px" => n / 36,
                       _ => null
                   };
        }

        /// <summary>
        /// text-shadow -> type and color: offsets all around (or 0 0 with blur) = outline; anything else, a shadow
        /// </summary>
        private static (ShadowType?, int[]) ParseTextShadow(string value)
        {
            if (Regex.IsMatch(value, @"^\s*none\s*$", RegexOptions.IgnoreCase))
                return (null, null);

            var shadows = Regex.Split(value, @",(?![^(]*\))")
                               .Select(part =>
                                       {
                                           List<double> lengths = [];
                                           int[] color = null;
                                           foreach (string token in Regex.Split(part.Trim(), @"\s+(?![^(]*\))"))
                                           {
                                               Match len = Regex.Match(token, @"^(-?[\d.]+)(px|em|vh)?$");
                                               if (len.Success && double.TryParse(len.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double length))
                                                   lengths.Add(length);
                                               else
                                                   color = ParseCssColor(token) ?? color;
                                           }

                                           return new
                                                  {
                                                      X = lengths.Count > 0 ? lengths[0] : 0,
                                                      Y = lengths.Count > 1 ? lengths[1] : 0,
                                                      Blur = lengths.Count > 2 ? lengths[2] : 0,
                                                      Color = color ?? [0, 0, 0, 255]
                                                  };
                                       })
                               .ToList();
            if (shadows.Count == 0)
                return (null, null);

            int[] shadowColor = shadows[0].Color;
            bool around = shadows.Count > 1 && shadows.Any(s => s.X < 0 || s.Y < 0) && shadows.Any(s => s.X > 0 || s.Y > 0);
            if (around || shadows.All(s => s.X == 0 && s.Y == 0))
                return (ShadowType.Glow, shadowColor);

            var shadow = shadows[0];
            if (shadow.Blur > 0)
                return (ShadowType.SoftShadow, shadowColor);

            if (Math.Abs(shadow.X) <= 1 && Math.Abs(shadow.Y) <= 1)
                return (ShadowType.Bevel, shadowColor);

            return (ShadowType.HardShadow, shadowColor);
        }

        /// <summary>
        /// CSS color -> [r, g, b, a] (0-255), or null
        /// </summary>
        private static int[] ParseCssColor(string value)
        {
            if (value == null)
                return null;

            string v = value.Trim().ToLowerInvariant();
            if (NamedColors.TryGetValue(v, out int[] named))
                return named;

            Match m = Regex.Match(v, @"^#([0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})$");
            if (m.Success)
            {
                string h = m.Groups[1].Value;
                if (h.Length <= 4)
                    h = string.Concat(h.Select(c => new string(c, 2)));

                int Channel(int i) => int.Parse(h.Substring(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return [Channel(0), Channel(2), Channel(4), h.Length == 8 ? Channel(6) : 255];
            }

            m = Regex.Match(v, @"^rgba?\((.*)\)$");
            if (m.Success)
            {
                string[] parts = Regex.Split(m.Groups[1].Value, @"[\s,/]+").Where(p => p.Length > 0).ToArray();
                if (parts.Length < 3)
                    return null;

                static double? ParseChannel(string p)
                {
                    bool percent = p.EndsWith("%");
                    if (!double.TryParse(percent ? p.Substring(0, p.Length - 1) : p, NumberStyles.Float, CultureInfo.InvariantCulture, out double n))
                        return null;

                    return percent ? n * 255 / 100 : n;
                }

                int[] color = new int[4];
                for (int i = 0; i < 3; i++)
                {
                    double? channel = ParseChannel(parts[i]);
                    if (channel == null)
                        return null;

                    color[i] = (int)Math.Round(Math.Min(Math.Max(channel.Value, 0), 255), MidpointRounding.AwayFromZero);
                }

                color[3] = 255;
                if (parts.Length > 3)
                {
                    string p = parts[3];
                    bool percent = p.EndsWith("%");
                    if (double.TryParse(percent ? p.Substring(0, p.Length - 1) : p, NumberStyles.Float, CultureInfo.InvariantCulture, out double a))
                    {
                        a = percent ? a * 255 / 100 : a * 255;
                        color[3] = (int)Math.Round(Math.Min(Math.Max(a, 0), 255), MidpointRounding.AwayFromZero);
                    }
                }
                return color;
            }

            return null;
        }

        /// <summary>
        /// Classes without a rule in STYLE: default WebVTT colors and YouTube's (colorRRGGBB, bg_colorRRGGBB)
        /// </summary>
        private static void ApplyDefaultClass(CueStyle style, string cls)
        {
            Match m = Regex.Match(cls, @"^(bg_)?color([0-9a-f]{6})$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                int[] color = ParseCssColor("#" + m.Groups[2].Value);
                if (m.Groups[1].Success)
                    style.Background = color;
                else
                    style.Color = color;

                return;
            }

            m = Regex.Match(cls, @"^(bg_)?([a-z]+)$");
            if (m.Success && DefaultClassColors.Contains(m.Groups[2].Value))
            {
                if (m.Groups[1].Success)
                    style.Background = NamedColors[m.Groups[2].Value];
                else
                    style.Color = NamedColors[m.Groups[2].Value];
            }
        }

        private static readonly Dictionary<string, string> Entities =
            new()
            {
                { "amp", "&" },
                { "lt", "<" },
                { "gt", ">" },
                { "nbsp", " " },
                { "lrm", "‎" },
                { "rlm", "‏" },
                { "quot", "\"" },
                { "apos", "'" }
            };

        private static string DecodeEntities(string s)
        {
            return Regex.Replace(
                s,
                @"&(#x[0-9a-f]+|#\d+|[a-z]+);",
                m =>
                {
                    string name = m.Groups[1].Value;
                    if (name[0] == '#')
                    {
                        bool isHex = name.Length > 1 && (name[1] == 'x' || name[1] == 'X');
                        if (int.TryParse(isHex ? name.Substring(2) : name.Substring(1), isHex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out int code) &&
                            code > 0 && code <= 0x10FFFF && (code < 0xD800 || code > 0xDFFF))
                        {
                            return char.ConvertFromUtf32(code);
                        }
                        return m.Value;
                    }

                    return Entities.TryGetValue(name.ToLowerInvariant(), out string entity) ? entity : m.Value;
                },
                RegexOptions.IgnoreCase
            );
        }

        /// <summary>
        /// Style of an open element (or of the whole cue, elem = null) according to the ::cue rules
        /// </summary>
        private static CueStyle GetElementStyle(ReadContext context, CueElement elem, string cueId, CueStyle baseStyle)
        {
            CueStyle style = baseStyle.Clone();
            if (elem != null)
            {
                if (elem.Tag == "b")
                    style.Bold = true;

                if (elem.Tag == "i")
                    style.Italic = true;

                if (elem.Tag == "u")
                    style.Underline = true;

                foreach (string cls in elem.Classes)
                {
                    ApplyDefaultClass(style, cls);
                }
            }

            foreach (CssRule rule in context.Rules)
            {
                if (rule.Selectors.Any(s => SelectorMatches(s, elem, cueId)))
                    ApplyDeclarations(style, rule.Declarations);
            }
            return style;
        }

        private class RubyState
        {
            public List<Segment> Base = [];
            public string Text = "";
            public bool InRt;
            public CueStyle TextStyle;
        }

        /// <summary>
        /// Segments of the cue text. Ruby becomes the 4 parts of the .ytt (base, "(", text, ")").
        /// </summary>
        private static List<Segment> ParseCueText(ReadContext context, Cue cue)
        {
            CueStyle root = GetElementStyle(context, null, cue.Id, new CueStyle());
            List<(string Tag, CueStyle Style)> stack = [(null, root)];
            List<Segment> result = [];
            double offset = 0;
            RubyState ruby = null;

            void Push(string text)
            {
                if (string.IsNullOrEmpty(text))
                    return;

                CueStyle topStyle = stack[stack.Count - 1].Style;
                if (ruby != null)
                {
                    if (ruby.InRt)
                    {
                        ruby.Text += text;
                        ruby.TextStyle = topStyle;
                    }
                    else
                    {
                        ruby.Base.Add(new Segment { Text = text, Style = topStyle, Offset = offset });
                    }
                    return;
                }

                result.Add(new Segment { Text = text, Style = topStyle, Offset = offset });
            }

            string[] knownTags = ["c", "b", "i", "u", "v", "lang", "ruby", "rt"];
            foreach (Match m in Regex.Matches(cue.Payload, @"<([^>]*)>|([^<]+)"))
            {
                if (m.Groups[2].Success)
                {
                    Push(DecodeEntities(m.Groups[2].Value));
                    continue;
                }

                string tagText = m.Groups[1].Value.Trim();
                double? time = ParseVttTime(tagText);
                if (time != null)
                {
                    offset = Math.Max(0, time.Value - cue.Start);
                    continue;
                }

                if (tagText.StartsWith("/"))
                {
                    string name = tagText.Substring(1).Trim().ToLowerInvariant();
                    if (name == "rt" && ruby != null)
                    {
                        ruby.InRt = false;
                    }
                    else if (name == "ruby" && ruby != null)
                    {
                        RubyState r = ruby;
                        ruby = null;
                        string baseText = string.Concat(r.Base.Select(b => b.Text));
                        if (r.Text.Length > 0 && baseText.Length > 0)
                        {
                            CueStyle baseStyle = r.Base[0].Style;
                            double baseOffset = r.Base[0].Offset;
                            result.Add(new Segment { Text = baseText, Style = baseStyle, Offset = baseOffset, Ruby = 1 });
                            result.Add(new Segment { Text = "(", Style = baseStyle, Offset = baseOffset, Ruby = 2 });
                            result.Add(new Segment { Text = r.Text, Style = r.TextStyle ?? baseStyle, Offset = baseOffset, Ruby = 4 });
                            result.Add(new Segment { Text = ")", Style = baseStyle, Offset = baseOffset, Ruby = 2 });
                        }
                        else
                        {
                            result.AddRange(r.Base);
                        }
                    }

                    // Close up to the element with that name (badly closed tags are tolerated)
                    int idx = stack.FindLastIndex(e => e.Tag == name);
                    if (idx > 0)
                        stack.RemoveRange(idx, stack.Count - idx);

                    continue;
                }

                Match tm = Regex.Match(tagText, @"^([a-z]+)((?:\.[\w-]+)*)(?:\s+(.*))?$", RegexOptions.IgnoreCase);
                if (!tm.Success)
                    continue;

                string tag = tm.Groups[1].Value.ToLowerInvariant();
                if (!knownTags.Contains(tag))
                    continue;

                CueElement elem =
                    new CueElement
                    {
                        Tag = tag,
                        Classes = tm.Groups[2].Value.Split('.').Where(c => c.Length > 0).ToList(),
                        Annotation = tm.Groups[3].Value.Trim()
                    };
                stack.Add((tag, GetElementStyle(context, elem, cue.Id, stack[stack.Count - 1].Style)));
                if (tag == "ruby")
                    ruby = new RubyState();

                if (tag == "rt" && ruby != null)
                    ruby.InRt = true;
            }

            if (ruby != null)
                result.AddRange(ruby.Base);

            if (result.Count == 0)
                result.Add(new Segment { Text = "", Style = root, Offset = 0 });

            return result;
        }

        private static string Hex(int[] color)
        {
            return $"#{color[0]:X2}{color[1]:X2}{color[2]:X2}";
        }

        /// <summary>
        /// Attributes of the &lt;pen&gt; (text with a leading space) for the style of a segment
        /// </summary>
        private static string GetPenAttributes(ReadContext context, CueStyle style)
        {
            StringBuilder a = new();
            double opacity = style.Opacity ?? 1;
            int[] fc = style.Color ?? [255, 255, 255, 255];
            a.Append($@" fc=""{Hex(fc)}""");

            // YouTube VTT made by YTSubConverter: pure black (hidden text) and #A0AAB4 (the padding zwsp) were invisible in the .ytt
            bool hidden = context.HiddenBlack && ((fc[0] == 0 && fc[1] == 0 && fc[2] == 0) || Hex(fc) == YtscHiddenColor);

            // 254 is the "opaque" of .ytt (255 makes Android ignore the color)
            int fo = hidden ? 0 : Math.Min((int)Math.Round(fc[3] * opacity, MidpointRounding.AwayFromZero), 254);
            a.Append($@" fo=""{fo}""");

            // Without a background in the CSS, the default VTT box (translucent black) applies, which is the one of .ytt.
            // In YouTube's VTT made by YTSubConverter, the box is usually off (effect styles), so there's no box.
            int[] bg = style.Background;
            if (hidden || (context.HiddenBlack && bg == null))
                a.Append(@" bo=""0""");
            else if (bg != null)
                a.Append($@" bc=""{Hex(bg)}"" bo=""{(int)Math.Round(bg[3] * opacity, MidpointRounding.AwayFromZero)}""");

            if (style.Bold)
                a.Append(@" b=""1""");

            if (style.Italic)
                a.Append(@" i=""1""");

            if (style.Underline)
                a.Append(@" u=""1""");

            if (style.Ruby != 0)
                a.Append($@" rb=""{style.Ruby}""");

            int fs = GetFontStyleId(style.FontFamily);
            if (fs != 0)
                a.Append($@" fs=""{fs}""");

            if (style.FontSize != null && Math.Abs(style.FontSize.Value - 1) > 0.005)
            {
                int sz = YttDocument.GetYouTubeFontScale((float)style.FontSize.Value);
                if (sz != 100)
                    a.Append($@" sz=""{sz}""");
            }

            if (style.ShadowType != null)
            {
                int et = style.ShadowType.Value switch
                         {
                             ShadowType.HardShadow => 1,
                             ShadowType.Bevel => 2,
                             ShadowType.Glow => 3,
                             _ => 4
                         };
                a.Append($@" et=""{et}"" ec=""{Hex(style.ShadowColor)}""");
            }

            return a.ToString();
        }

        private static int GetFontStyleId(string family)
        {
            if (string.IsNullOrEmpty(family))
                return 0;

            if (family == "small-caps")
                return 7;

            foreach (string raw in family.Split(','))
            {
                string name = raw.Trim().Trim('"', '\'');
                if (GenericFonts.TryGetValue(name.ToLowerInvariant(), out int generic))
                    return generic;

                int id = YttDocument.GetFontStyleId(name);
                if (id != 0)
                    return id;
            }
            return 0;
        }

        /// <summary>
        /// &lt;wp&gt; attributes for the cue settings; null for the default position (bottom center)
        /// </summary>
        private static string GetWindowPosition(ReadContext context, Dictionary<string, string> settings, Dictionary<string, Dictionary<string, string>> regions)
        {
            int row = 2;
            double y = 100;
            bool hasLine = false;
            bool hasPosition = false;

            string align = (settings.TryGetValue("align", out string alignValue) ? alignValue : "center").ToLowerInvariant();
            int col = align is "start" or "left" ? 0 : align is "end" or "right" ? 2 : 1;
            double x = new[] { 0, 50, 100 }[col];

            settings.TryGetValue("line", out string lineSetting);
            settings.TryGetValue("position", out string positionSetting);

            if (settings.TryGetValue("region", out string regionId) && regions.TryGetValue(regionId, out Dictionary<string, string> region) &&
                lineSetting == null && positionSetting == null)
            {
                double[] viewportAnchor = ParsePercentPair(region.TryGetValue("viewportanchor", out string vp) ? vp : "0%,100%");
                double[] regionAnchor = ParsePercentPair(region.TryGetValue("regionanchor", out string ra) ? ra : "0%,100%");
                if (!double.IsNaN(viewportAnchor[0]) && !double.IsNaN(viewportAnchor[1]))
                {
                    x = viewportAnchor[0];
                    y = viewportAnchor[1];
                    col = regionAnchor[0] <= 25 ? 0 : regionAnchor[0] >= 75 ? 2 : 1;
                    row = regionAnchor[1] <= 25 ? 0 : regionAnchor[1] >= 75 ? 2 : 1;
                    hasLine = hasPosition = true;
                }
            }

            if (lineSetting != null)
            {
                string[] parts = lineSetting.Split(',');
                string value = parts[0];
                string lineAlign = parts.Length > 1 ? parts[1] : null;
                int? lineRow = lineAlign is "center" or "middle" ? 1 : lineAlign == "end" ? 2 : null;
                Match pct = Regex.Match(value, @"^(-?[\d.]+)%$");
                if (pct.Success && double.TryParse(pct.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double linePct))
                {
                    y = linePct;
                    row = lineRow ?? 0;
                    hasLine = true;
                }
                else if (Regex.IsMatch(value, @"^-?\d+$"))
                {
                    int n = int.Parse(value, CultureInfo.InvariantCulture);
                    if (n >= 0)
                    {
                        y = n * LineHeightPercent;
                        row = lineRow ?? 0;
                    }
                    else
                    {
                        y = 100 + (n + 1) * LineHeightPercent;
                        row = lineRow ?? 2;
                    }
                    hasLine = n != -1;
                }
            }

            if (positionSetting != null)
            {
                string[] parts = positionSetting.Split(',');
                string posAlign = parts.Length > 1 ? parts[1] : null;
                Match pm = Regex.Match(parts[0], @"^([\d.]+)%$");
                if (pm.Success && double.TryParse(pm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double posPct))
                {
                    x = posPct;
                    hasPosition = true;
                    if (posAlign == "line-left")
                        col = 0;
                    else if (posAlign == "line-right")
                        col = 2;
                    else if (posAlign is "center" or "middle")
                        col = 1;
                }
            }

            if (!hasLine && !hasPosition && col == 1)
                return null;

            if (col == 1 && row == 2 && Math.Abs(x - 50) < 2 && y >= 85)
                return null;

            // YouTube writes the .ytt coordinates directly; in a regular VTT, the percentage is of the screen
            int ToYouTube(double pct)
            {
                double value = context.YouTube ? pct : (pct - 2) / 0.96;
                return (int)Math.Min(Math.Max(Math.Round(value, MidpointRounding.AwayFromZero), 0), 100);
            }

            return $@" ap=""{row * 3 + col}"" ah=""{ToYouTube(x)}"" av=""{ToYouTube(y)}""";
        }

        private static double[] ParsePercentPair(string value)
        {
            return value.Split(',')
                        .Select(v => double.TryParse(Regex.Match(v.Trim(), @"^-?[\d.]+").Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : double.NaN)
                        .Concat([double.NaN, double.NaN])
                        .Take(2)
                        .ToArray();
        }

        #endregion

        #region Writing

        private static string ShadowCss(ShadowType type, string c)
        {
            return type switch
                   {
                       ShadowType.Glow => $"-1px -1px 0 {c}, 1px -1px 0 {c}, -1px 1px 0 {c}, 1px 1px 0 {c}, 0 0 2px {c}",
                       ShadowType.Bevel => $"1px 1px 0 {c}",
                       ShadowType.HardShadow => $"2px 2px 0 {c}",
                       _ => $"2px 2px 4px {c}"
                   };
        }

        /// <summary>
        /// CSS family for each .ytt font style (with the generic one as fallback)
        /// </summary>
        private static readonly Dictionary<int, string> FontFamilies =
            new()
            {
                { 1, @"""Courier New"", monospace" },
                { 2, @"""Times New Roman"", serif" },
                { 3, @"""Lucida Console"", monospace" },
                { 5, @"""Comic Sans MS"", fantasy" },
                { 6, @"""Monotype Corsiva"", cursive" }
            };

        private static string CssColor(Color color)
        {
            if (color.A >= 254)
                return $"#{color.R:X2}{color.G:X2}{color.B:X2}";

            double alpha = Math.Round(color.A / 255.0 * 1000, MidpointRounding.AwayFromZero) / 1000;
            return $"rgba({color.R},{color.G},{color.B},{alpha.ToString(CultureInfo.InvariantCulture)})";
        }

        private static string FormatTime(TimeSpan time)
        {
            long t = Math.Max(0, (long)Math.Round(time.TotalMilliseconds, MidpointRounding.AwayFromZero));
            return $"{t / 3600000:00}:{t / 60000 % 60:00}:{t / 1000 % 60:00}.{t % 1000:000}";
        }

        /// <summary>
        /// CSS declarations of the class of a section (color, background, font, size, shadow)
        /// </summary>
        private static string GetSectionCss(Section section)
        {
            List<string> declarations = [];
            if (!section.ForeColor.IsEmpty)
                declarations.Add($"color: {CssColor(section.ForeColor)}");

            if (!section.BackColor.IsEmpty)
                declarations.Add($"background-color: {(section.BackColor.A == 0 ? "transparent" : CssColor(section.BackColor))}");

            int fs = YttDocument.GetFontStyleId(section.Font);
            if (FontFamilies.TryGetValue(fs, out string family))
                declarations.Add($"font-family: {family}");

            if (fs == 7)
                declarations.Add("font-variant: small-caps");

            if (Math.Abs(section.Scale - 1) > 0.005)
                declarations.Add($"font-size: {(int)Math.Round(section.Scale * 100, MidpointRounding.AwayFromZero)}%");

            List<string> shadows = section.ShadowColors.Select(p => ShadowCss(p.Key, CssColor(p.Value))).ToList();
            if (shadows.Count > 0)
                declarations.Add($"text-shadow: {string.Join(", ", shadows)}");

            return string.Join("; ", declarations);
        }

        /// <summary>
        /// Settings (line/position/align) that put the anchor of the line in the right place
        /// </summary>
        private string GetCueSettings(Line line)
        {
            AnchorPoint anchor = line.AnchorPoint;
            int col = AnchorPointUtil.IsLeftAligned(anchor) ? 0 : AnchorPointUtil.IsRightAligned(anchor) ? 2 : 1;
            int row = AnchorPointUtil.IsTopAligned(anchor) ? 0 : AnchorPointUtil.IsMiddleAligned(anchor) ? 1 : 2;
            string align = new[] { "start", "center", "end" }[col];
            string posAlign = new[] { "line-left", "center", "line-right" }[col];
            string lineAlign = new[] { "start", "center", "end" }[row];

            double x;
            double y;
            if (line.Position == null)
            {
                if (col == 1 && row == 2)
                    return "";

                x = new[] { 5, 50, 95 }[col];
                y = new[] { 5, 50, 95 }[row];
            }
            else
            {
                x = ClampPercent(line.Position.Value.X / VideoDimensions.Width * 100);
                y = ClampPercent(line.Position.Value.Y / VideoDimensions.Height * 100);
            }

            static string N(double v) => (Math.Round(v * 100, MidpointRounding.AwayFromZero) / 100).ToString(CultureInfo.InvariantCulture);
            return $" line:{N(y)}%,{lineAlign} position:{N(x)}%,{posAlign} align:{align}";
        }

        private static double ClampPercent(double v)
        {
            return Math.Min(Math.Max(v, 0), 100);
        }

        private static string EscapeText(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        public override void Save(TextWriter writer)
        {
            KeyedList classes = new();
            List<string> cues = [];

            foreach (Line line in Lines.Where(l => l.End > l.Start && l.Sections.Any(s => s.Text.Length > 0)))
            {
                StringBuilder text = new();
                TimeSpan lastOffset = TimeSpan.Zero;
                List<Section> sections = line.Sections;
                for (int i = 0; i < sections.Count; i++)
                {
                    Section section = sections[i];
                    if (section.StartOffset > lastOffset)
                    {
                        text.Append($"<{FormatTime(line.Start - TimeBase + section.StartOffset)}>");
                        lastOffset = section.StartOffset;
                    }

                    if (section.RubyPart == RubyPart.Base && i + 3 < sections.Count)
                    {
                        text.Append($"<ruby>{GetSectionText(section, classes)}<rt>{GetSectionText(sections[i + 2], classes)}</rt></ruby>");
                        i += 3;
                        continue;
                    }

                    text.Append(GetSectionText(section, classes));
                }

                // An empty line inside the cue would end the block: it becomes a non-breaking space
                string cueText = Regex.Replace(text.ToString(), @"\r\n|\r", "\n");
                cueText = Regex.Replace(cueText, @"\n(?=\n)", "\n&nbsp;").Replace("-->", "--&gt;");
                if (cueText.StartsWith("\n"))
                    cueText = "&nbsp;" + cueText;

                cues.Add($"{FormatTime(line.Start - TimeBase)} --> {FormatTime(line.End - TimeBase)}{GetCueSettings(line)}\n{cueText}");
            }

            List<string> output = ["WEBVTT" + (string.IsNullOrEmpty(Language) ? "" : $"\nLanguage: {Language}"), ""];
            if (classes.Items.Count > 0)
            {
                output.Add("STYLE");
                output.AddRange(classes.Items.Select((css, id) => $"::cue(.s{id}) {{ {css}; }}"));
                output.Add("");
            }

            foreach (string cue in cues)
            {
                output.Add(cue);
                output.Add("");
            }

            writer.Write(string.Join("\n", output));
        }

        /// <summary>
        /// Text of a section with the style class and &lt;b&gt;/&lt;i&gt;/&lt;u&gt;
        /// </summary>
        private static string GetSectionText(Section section, KeyedList classes)
        {
            string text = EscapeText(section.Text);
            if (section.Underline)
                text = $"<u>{text}</u>";

            if (section.Italic)
                text = $"<i>{text}</i>";

            if (section.Bold)
                text = $"<b>{text}</b>";

            string css = GetSectionCss(section);
            if (css.Length > 0)
                text = $"<c.s{classes.IdOf(css)}>{text}</c>";

            return text;
        }

        #endregion
    }
}
