using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;

namespace YTSubConverter.Shared.Formats.Ass
{
    internal record struct AssDocumentItem(AssDocumentSection Section, string Type, List<string> Values)
    {
        public readonly string GetString(string field)
        {
            return Values[Section.Format[field]];
        }

        public readonly int GetInt(string field, int defaultValue = 0)
        {
            return int.TryParse(GetString(field), out int result) ? result : defaultValue;
        }

        public readonly float GetFloat(string field, float defaultValue = 0)
        {
            return float.TryParse(GetString(field), NumberStyles.Any, CultureInfo.InvariantCulture, out float result) ? result : defaultValue;
        }

        public readonly bool GetBool(string field, bool defaultValue = false)
        {
            return Convert.ToBoolean(GetInt(field, Convert.ToInt32(defaultValue)));
        }

        public readonly Color GetColor(string field)
        {
            string value = GetString(field);

            // Leading zeros are optional, e.g. FFmpeg writes &Hffffff and &H0
            Match match = Regex.Match(value, "^&[Hh]([0-9A-Fa-f]{1,8})&?$");
            if (!match.Success)
                throw new FormatException(string.Format(Resources.IsNotAValidColor, value));

            uint abgr = uint.Parse(match.Groups[1].Value, NumberStyles.AllowHexSpecifier);
            byte a = (byte)(255 - (abgr >> 24));
            byte r = (byte)abgr;
            byte g = (byte)(abgr >> 8);
            byte b = (byte)(abgr >> 16);
            return Color.FromArgb(a, r, g, b);
        }

        public readonly DateTime GetTimestamp(string field)
        {
            string value = GetString(field);
            Match match = Regex.Match(value, @"^(\d+):(\d\d):(\d\d)\.(\d\d)$");
            if (!match.Success)
                throw new FormatException(string.Format(Resources.IsNotAValidTimestamp, value));

            return new DateTime(
                SubtitleDocument.TimeBase.Year,
                SubtitleDocument.TimeBase.Month,
                SubtitleDocument.TimeBase.Day,
                0,
                int.Parse(match.Groups[2].Value),
                int.Parse(match.Groups[3].Value),
                int.Parse(match.Groups[4].Value) * 10
            ).AddHours(int.Parse(match.Groups[1].Value));
        }

        public readonly override string ToString()
        {
            return Type;
        }
    }
}
