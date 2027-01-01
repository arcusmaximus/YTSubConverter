using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using YTSubConverter.Shared.Formats.Ass;
using YTSubConverter.Shared.Formats.Ttml;
using YTSubConverter.Shared.Util;

namespace YTSubConverter.Shared.Formats
{
    public abstract class SubtitleDocument
    {
        public static readonly DateTime TimeBase = new(2000, 1, 1);

        protected SubtitleDocument()
        {
            VideoDimensions = new Size(1280, 720);
            LineMergeType = LineMergeType.MoveNew;
        }

        protected SubtitleDocument(SubtitleDocument doc)
        {
            VideoDimensions = doc.VideoDimensions;
            LineMergeType = doc.LineMergeType;
            Lines.AddRange(doc.Lines.Where(l => l.Sections.Any(s => s.Text.Length > 0)));
        }

        public Size VideoDimensions
        {
            get;
            protected set;
        }

        public LineMergeType LineMergeType
        {
            get;
            protected set;
        }

        public List<Line> Lines { get; } = [];

        public static bool IsExtensionSupported(string extension)
        {
            return GetLoader(extension) != null;
        }

        public static SubtitleDocument Load(string filePath)
        {
            filePath = PathUtil.ToSafePath(filePath);

            // Files downloaded from the internet often have no extension or the wrong one, so the content decides
            string extension = DetectFormat(filePath) ?? Path.GetExtension(filePath);
            Func<string, SubtitleDocument> loader = GetLoader(extension);
            if (loader == null)
                throw new NotSupportedException();

            return loader(filePath);
        }

        /// <summary>
        /// Detects the format of a subtitle file by its content. Returns the extension of the format,
        /// or null if it's not recognized.
        /// </summary>
        public static string DetectFormat(string filePath)
        {
            string text;
            try
            {
                using StreamReader reader = new(filePath, Encoding.UTF8, true);
                char[] buffer = new char[64 * 1024];
                int length = reader.ReadBlock(buffer, 0, buffer.Length);
                text = new string(buffer, 0, length).TrimStart('\uFEFF');
            }
            catch (IOException)
            {
                return null;
            }

            return DetectFormatFromText(text);
        }

        public static string DetectFormatFromText(string text)
        {
            if (Json3Document.LooksLikeJson3(text))
                return ".json3";

            // srv3/ytt: XML whose root is <timedtext> (there may be a declaration, comments or whitespace before it)
            if (Regex.IsMatch(text, @"^\s*(<\?xml[^>]*\?>\s*)?(<!--[\s\S]*?-->\s*)*<timedtext[\s>]"))
                return ".ytt";

            // TTML/DFXP: XML whose root is <tt> (with or without prefix)
            if (Regex.IsMatch(text, @"^\s*(<\?xml[^>]*\?>\s*)?(<!--[\s\S]*?-->\s*)*<([\w-]+:)?tt[\s>]"))
                return ".ttml";

            // WebVTT: starts with "WEBVTT" (checked before .srt, which has similar timestamps)
            if (VttDocument.LooksLikeVtt(text))
                return ".vtt";

            if (Regex.IsMatch(text, @"^\s*\[(Script Info|V4\+? Styles|Events)\]\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline) &&
                Regex.IsMatch(text, @"^\s*(Dialogue|Comment|Style)\s*:", RegexOptions.IgnoreCase | RegexOptions.Multiline))
            {
                return ".ass";
            }

            if (Regex.IsMatch(text, @"^\s*\d+:\d{1,2}:\d{1,2}[.,]\d+\s*-->\s*\d+:\d{1,2}:\d{1,2}[.,]\d+", RegexOptions.Multiline))
                return ".srt";

            if (Regex.IsMatch(text, @"^\s*\d+:\d{1,2}:\d{1,2}[.,]\d+,\d+:\d{1,2}:\d{1,2}[.,]\d+\s*$", RegexOptions.Multiline))
                return ".sbv";

            return null;
        }

        public static SubtitleDocument Convert(SubtitleDocument doc, string newExtension, bool visual, ITextMeasurer textMeasurer = null)
        {
            switch (newExtension?.ToLower())
            {
                case ".ass":
                    return visual ? new VisualizingAssDocument(doc, textMeasurer) : new AssDocument(doc);

                case ".sbv":
                    return new SbvDocument(doc);

                case ".srt":
                    return new SrtDocument(doc);

                case ".srv3":
                case ".ytt":
                    return new YttDocument(doc);

                case ".xml":
                case ".ttml":
                case ".dfxp":
                    return new TtmlDocument(doc);

                case ".vtt":
                case ".webvtt":
                    return new VttDocument(doc);

                default:
                    throw new NotSupportedException("Destination format not supported");
            }
        }

        private static Func<string, SubtitleDocument> GetLoader(string extension)
        {
            switch (extension?.ToLower())
            {
                case ".ass":
                    return filePath => new AssDocument(filePath, AssStyleOptionsList.LoadFromFile().Concat(AssStyleOptionsList.LoadFromString(Resources.DefaultStyleOptions)).ToList());

                case ".sbv":
                    return filePath => new SbvDocument(filePath);

                case ".srt":
                    return filePath => new SrtDocument(filePath);

                case ".srv3":
                case ".ytt":
                    return filePath => new YttDocument(filePath);

                case ".xml":
                case ".ttml":
                case ".dfxp":
                    return filePath => new TtmlDocument(filePath);

                case ".json3":
                case ".json":
                    return filePath => new Json3Document(filePath);

                case ".vtt":
                case ".webvtt":
                    return filePath => new VttDocument(filePath);

                default:
                    return null;
            }
        }

        public void SortLines()
        {
            List<Line> sortedLines = Lines.OrderBy(l => l.Start).ToList();
            Lines.Clear();
            Lines.AddRange(sortedLines);
        }

        public void MergeSimultaneousLines()
        {
            List<Line> lines = Lines.Where(l => l.Start < l.End)
                                    .OrderBy(l => l.Start)     // Use OrderBy to get a stable sort (List.Sort() is unstable)
                                    .ToList();

            int i = 0;
            while (i < lines.Count)
            {
                if (lines[i].Position != null)
                {
                    i++;
                    continue;
                }

                Line firstLine = lines[i];
                Line secondLine = null;

                int j = i + 1;
                while (j < lines.Count && lines[j].Start < lines[i].End)
                {
                    if (lines[j].Position == null && lines[j].AnchorPoint == firstLine.AnchorPoint)
                    {
                        secondLine = lines[j];
                        break;
                    }
                    j++;
                }

                if (secondLine == null)
                {
                    i++;
                    continue;
                }

                lines.RemoveAt(j);
                lines.RemoveAt(i);

                if (firstLine.Start < secondLine.Start)
                    InsertConcatenedLine(lines, i, firstLine.Start, secondLine.Start, false, firstLine);

                if (AnchorPointUtil.IsBottomAligned(firstLine.AnchorPoint) ^ (LineMergeType == LineMergeType.MoveExisting))
                    InsertConcatenedLine(lines, i, secondLine.Start, TimeUtil.Min(firstLine.End, secondLine.End), false, secondLine, firstLine);
                else
                    InsertConcatenedLine(lines, i, secondLine.Start, TimeUtil.Min(firstLine.End, secondLine.End), false, firstLine, secondLine);

                if (firstLine.End < secondLine.End)
                    InsertConcatenedLine(lines, i, firstLine.End, secondLine.End, true, secondLine);
                else if (secondLine.End < firstLine.End)
                    InsertConcatenedLine(lines, i, secondLine.End, firstLine.End, false, firstLine);
            }

            Lines.Clear();
            Lines.AddRange(lines);
        }

        private static void InsertConcatenedLine(List<Line> targetList, int baseIndex, DateTime start, DateTime end, bool afterEqualStart, params Line[] sourceLines)
        {
            Line line = (Line)sourceLines[0].Clone();
            for (int i = 1; i < sourceLines.Length; i++)
            {
                if (sourceLines[i].Sections.Count == 0)
                    continue;

                int firstNewSectionIdx = line.Sections.Count;
                line.Sections.AddRange(sourceLines[i].Sections.Select(s => (Section)s.Clone()));
                line.Sections[firstNewSectionIdx].Text = "\r\n" + line.Sections[firstNewSectionIdx].Text;
            }

            line.Start = start;
            line.End = end;

            int index = baseIndex;
            while (index < targetList.Count && (afterEqualStart ? targetList[index].Start <= start : targetList[index].Start < start))
            {
                index++;
            }

            targetList.Insert(index, line);
        }

        public void MergeIdenticallyFormattedSections()
        {
            foreach (Line line in Lines)
            {
                MergeIdenticallyFormattedSections(line);
            }
        }

        protected static void MergeIdenticallyFormattedSections(Line line)
        {
            SectionFormatComparer comparer = new();
            int i = 0;
            while (i < line.Sections.Count - 1)
            {
                if (comparer.Equals(line.Sections[i], line.Sections[i + 1]) && line.Sections[i].StartOffset == line.Sections[i + 1].StartOffset)
                {
                    line.Sections[i].Text += line.Sections[i + 1].Text;
                    line.Sections.RemoveAt(i + 1);
                }
                else
                {
                    i++;
                }
            }
        }

        protected static void MoveLineBreaksToSeparateSections(Line line)
        {
            for (int sectionIdx = line.Sections.Count - 1; sectionIdx >= 0; sectionIdx--)
            {
                Section section = line.Sections[sectionIdx];
                Match match = Regex.Match(section.Text, @"([\r\n]+|[^\r\n]+)+");
                if (!match.Success || match.Groups[1].Captures.Count == 1)
                    continue;

                line.Sections.RemoveAt(sectionIdx);
                for (int i = 0; i < match.Groups[1].Captures.Count; i++)
                {
                    Section subSection = (Section)section.Clone();
                    subSection.Text = match.Groups[1].Captures[i].Value;
                    line.Sections.Insert(sectionIdx + i, subSection);
                }
            }
        }

        protected static Dictionary<T, int> ExtractAttributes<T>(IEnumerable<T> objects, IEqualityComparer<T> comparer)
        {
            Dictionary<T, int> attributes = new(comparer);
            foreach (T attr in objects)
            {
                if (!attributes.ContainsKey(attr))
                    attributes.Add(attr, 1 + attributes.Count);
            }
            return attributes;
        }

        public void CloseGaps()
        {
            SortedList<DateTime, object> startTimes = [];
            foreach (Line line in Lines)
            {
                startTimes[line.Start] = null;
            }

            foreach (Line line in Lines)
            {
                int endTimeIdx = startTimes.Keys.BinarySearchIndexAtOrAfter(line.End);

                int timeGapBefore = endTimeIdx > 0 ? (int)(line.End - startTimes.Keys[endTimeIdx - 1]).TotalMilliseconds : int.MaxValue;
                int timeGapAfter = endTimeIdx < startTimes.Count ? (int)(startTimes.Keys[endTimeIdx] - line.End).TotalMilliseconds : int.MaxValue;

                if (timeGapBefore < 50 && timeGapBefore < timeGapAfter)
                    endTimeIdx--;
                else if (timeGapAfter < 50 && timeGapAfter <= timeGapBefore)
                    ;
                else
                    continue;

                line.End = startTimes.Keys[endTimeIdx];
            }
        }

        public PointF GetDefaultPosition(AnchorPoint anchorPoint)
        {
            float left = VideoDimensions.Width * 0.02f;
            float center = VideoDimensions.Width / 2.0f;
            float right = VideoDimensions.Width * 0.98f;

            float top = VideoDimensions.Height * 0.02f;
            float middle = VideoDimensions.Height / 2.0f;
            float bottom = VideoDimensions.Height * 0.98f;

            switch (anchorPoint)
            {
                case AnchorPoint.TopLeft:
                    return new PointF(left, top);

                case AnchorPoint.TopCenter:
                    return new PointF(center, top);

                case AnchorPoint.TopRight:
                    return new PointF(right, top);

                case AnchorPoint.MiddleLeft:
                    return new PointF(left, middle);

                case AnchorPoint.Center:
                    return new PointF(center, middle);

                case AnchorPoint.MiddleRight:
                    return new PointF(right, middle);

                case AnchorPoint.BottomLeft:
                    return new PointF(left, bottom);

                case AnchorPoint.BottomCenter:
                    return new PointF(center, bottom);

                case AnchorPoint.BottomRight:
                    return new PointF(right, bottom);

                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        public void Save(string filePath)
        {
            using Stream stream = File.Open(PathUtil.ToSafePath(filePath), FileMode.Create, FileAccess.Write);
            Save(stream);
        }

        public void Save(Stream stream)
        {
            using StreamWriter writer = new(stream, Encoding.UTF8, 1024, true);
            Save(writer);
        }

        public virtual void Save(TextWriter writer)
        {
            throw new NotImplementedException();
        }
    }
}
