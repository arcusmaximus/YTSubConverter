using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using YTSubConverter.Shared.Util;

namespace YTSubConverter.Shared.Formats
{
    /// <summary>
    /// YouTube's "json3" format (what the player downloads from /api/timedtext?fmt=json3). It's the same model as
    /// srv3/.ytt, only in JSON:
    ///   pens[]           -> &lt;pen&gt;  (the index in the array is the id)
    ///   wsWinStyles[]    -> &lt;ws&gt;
    ///   wpWinPositions[] -> &lt;wp&gt;
    ///   events[]         -> &lt;p&gt;, and each item of segs[] -> &lt;s&gt;
    /// The reader translates the JSON to srv3 and reuses the .ytt reader, which already undoes the tricks of the writer
    /// (padding spaces, invisible copy for dark text on Android, karaoke...). Read only.
    /// </summary>
    public class Json3Document : YttDocument
    {
        private static readonly (string Field, string Attribute)[] PenFields =
            [
                ("bAttr", "b"),
                ("iAttr", "i"),
                ("uAttr", "u"),
                ("fsFontStyle", "fs"),
                ("szPenSize", "sz"),
                ("ofOffset", "of"),
                ("fcForeColor", "fc"),
                ("foForeAlpha", "fo"),
                ("bcBackColor", "bc"),
                ("boBackAlpha", "bo"),
                ("etEdgeType", "et"),
                ("ecEdgeColor", "ec"),
                ("rbRuby", "rb"),
                ("hgHorizGroup", "hg")
            ];

        private static readonly HashSet<string> ColorFields = ["fcForeColor", "bcBackColor", "ecEdgeColor"];

        private static readonly (string Field, string Attribute)[] WindowStyleFields =
            [
                ("juJustifCode", "ju"),
                ("pdPrintDir", "pd"),
                ("sdScrollDir", "sd")
            ];

        private static readonly (string Field, string Attribute)[] WindowPositionFields =
            [
                ("apPoint", "ap"),
                ("ahHorPos", "ah"),
                ("avVerPos", "av")
            ];

        private static readonly (string Field, string Attribute)[] EventFields =
            [
                ("tStartMs", "t"),
                ("dDurationMs", "d"),
                ("wpWinPosId", "wp"),
                ("wsWinStyleId", "ws"),
                ("pPenId", "p")
            ];

        private static readonly (string Field, string Attribute)[] SegmentFields =
            [
                ("pPenId", "p"),
                ("tOffsetMs", "t")
            ];

        public Json3Document(string filePath)
            : base(new StringReader(ToSrv3(File.ReadAllText(filePath))))
        {
        }

        public Json3Document(TextReader reader)
            : base(new StringReader(ToSrv3(reader.ReadToEnd())))
        {
        }

        /// <summary>
        /// Whether the text looks like a json3 file (a JSON object with "events" or "wireMagic")
        /// </summary>
        public static bool LooksLikeJson3(string text)
        {
            return Regex.IsMatch(text, @"^﻿?\s*\{") &&
                   Regex.IsMatch(text.Length > 4096 ? text.Substring(0, 4096) : text, @"""(events|wireMagic)""\s*:");
        }

        /// <summary>
        /// Converts the text of a json3 file to the equivalent srv3 XML
        /// </summary>
        public static string ToSrv3(string json)
        {
            if (JsonReader.Parse(json) is not Dictionary<string, object> data || !(data.TryGetValue("events", out object eventsObj) && eventsObj is List<object> events))
                throw new InvalidDataException("The json3 file has no \"events\" list");

            StringBuilder xml = new();
            xml.Append(@"<?xml version=""1.0"" encoding=""utf-8""?><timedtext format=""3""><head>");
            AppendElements(xml, "pen", data, "pens", PenFields);
            AppendElements(xml, "ws", data, "wsWinStyles", WindowStyleFields);
            AppendElements(xml, "wp", data, "wpWinPositions", WindowPositionFields);
            xml.Append("</head><body>");

            foreach (Dictionary<string, object> evt in events.OfType<Dictionary<string, object>>())
            {
                // Events without segs only define windows (automatic captions); they have no text
                if (!evt.TryGetValue("segs", out object segsObj) || segsObj is not List<object> segs || segs.Count == 0)
                    continue;

                xml.Append("<p");
                AppendAttributes(xml, evt, EventFields);
                xml.Append('>');
                foreach (object segObj in segs)
                {
                    Dictionary<string, object> seg = segObj as Dictionary<string, object>;
                    xml.Append("<s");
                    AppendAttributes(xml, seg, SegmentFields);
                    xml.Append('>');
                    if (seg != null && seg.TryGetValue("utf8", out object text) && text != null)
                        xml.Append(EscapeXml(System.Convert.ToString(text, CultureInfo.InvariantCulture)));

                    xml.Append("</s>");
                }
                xml.Append("</p>");
            }

            xml.Append("</body></timedtext>");
            return xml.ToString();
        }

        private static void AppendElements(StringBuilder xml, string name, Dictionary<string, object> data, string listName, (string Field, string Attribute)[] fields)
        {
            if (!data.TryGetValue(listName, out object listObj) || listObj is not List<object> list)
                return;

            for (int id = 0; id < list.Count; id++)
            {
                xml.Append($@"<{name} id=""{id}""");
                AppendAttributes(xml, list[id] as Dictionary<string, object>, fields);
                xml.Append("/>");
            }
        }

        private static void AppendAttributes(StringBuilder xml, Dictionary<string, object> obj, (string Field, string Attribute)[] fields)
        {
            if (obj == null)
                return;

            foreach ((string field, string attribute) in fields)
            {
                if (!obj.TryGetValue(field, out object value) || value == null)
                    continue;

                string attrValue;
                if (ColorFields.Contains(field) && value is double color)
                    attrValue = "#" + ((long)color & 0xFFFFFF).ToString("X6");
                else if (value is double number)
                    attrValue = number.ToString("R", CultureInfo.InvariantCulture);
                else if (value is bool flag)
                    attrValue = flag ? "1" : "0";
                else
                    attrValue = System.Convert.ToString(value, CultureInfo.InvariantCulture);

                xml.Append($@" {attribute}=""{EscapeXml(attrValue).Replace("\"", "&quot;")}""");
            }
        }

        internal static string EscapeXml(string text)
        {
            // Characters that XML 1.0 doesn't accept (srv3 would never have them)
            text = Regex.Replace(text, @"[\u0000-\u0008\u000B\u000C\u000E-\u001F￾￿]", "");
            return text.Replace("&", "&amp;")
                       .Replace("<", "&lt;")
                       .Replace(">", "&gt;")
                       .Replace("\r", "&#13;");
        }
    }
}
