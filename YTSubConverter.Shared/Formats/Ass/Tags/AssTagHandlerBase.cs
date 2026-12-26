using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using YTSubConverter.Shared.Animations;
using YTSubConverter.Shared.Util;

namespace YTSubConverter.Shared.Formats.Ass.Tags
{
    internal abstract class AssTagHandlerBase
    {
        public abstract string Tag
        {
            get;
        }

        public abstract bool AffectsWholeLine
        {
            get;
        }

        /// <summary>
        /// For whole-line tags: only the first tag of a group counts in a line. Tags that share a group
        /// (like \pos and \move, or \fad and \fade) exclude each other, as in libass/VSFilter.
        /// </summary>
        public virtual string WholeLineGroup => Tag;

        public abstract void Handle(AssTagContext context, string arg);

        protected static bool TryParseInt(string arg, out int value)
        {
            arg = arg.Replace("(", "")
                     .Replace(")", "")
                     .Replace(" ", "");
            return int.TryParse(arg, out value);
        }

        protected static int ParseInt(string arg)
        {
            TryParseInt(arg, out int value);
            return value;
        }

        protected static bool TryParseFloat(string arg, out float value)
        {
            arg = arg.Replace("(", "")
                     .Replace(")", "")
                     .Replace(" ", "");
            return float.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        protected static int ParseHex(string arg)
        {
            arg = arg.Replace("&", "")
                     .Replace("H", "")
                     .Replace("(", "")
                     .Replace(")", "");
            int.TryParse(arg, NumberStyles.AllowHexSpecifier | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out int value);
            return value;
        }

        protected static List<float> ParseFloatList(string arg)
        {
            List<string> items = ParseStringList(arg);
            if (items == null)
                return null;

            List<float> list = [];
            foreach (string item in items)
            {
                float.TryParse(item.Replace(" ", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float value);
                list.Add(value);
            }
            return list;
        }

        protected static List<string> ParseStringList(string arg)
        {
            if (string.IsNullOrWhiteSpace(arg))
                return [];

            arg = arg.Trim();
            if (!arg.StartsWith("("))
                return null;

            return arg.Replace("(", "")
                      .Replace(")", "")
                      .Split(',')
                      .Select(i => i.Trim())
                      .ToList();
        }

        protected static Color ParseColor(string arg, int alpha)
        {
            int bgr = ParseHex(arg);
            byte r = (byte)bgr;
            byte g = (byte)(bgr >> 8);
            byte b = (byte)(bgr >> 16);
            return Color.FromArgb(alpha, r, g, b);
        }

        /// <summary>
        /// Like in libass, a fixed color tag (\c, \2c, \3c, \4c) that comes after a \t only fixes the color,
        /// and the alpha change of the \t keeps going; a fixed alpha tag (\alpha, \1a...) only fixes the alpha,
        /// and the color change of the \t keeps going. Previously the tag removed the whole animation, so in
        /// <c>{\alpha&amp;HFF&amp;\t(0,20,\alpha&amp;H00&amp;)\c&amp;H3B3B3B&amp;}P</c> the letter never appeared.
        /// <paramref name="pin"/> receives the color at each end of the animation and returns it with the fixed part
        /// replaced; an animation that no longer changes anything is removed.
        /// </summary>
        protected static void PinAnimations<T>(AssSection section, Func<T, bool> predicate, Func<Color, T, Color> pin)
            where T : ColorAnimation
        {
            for (int i = section.Animations.Count - 1; i >= 0; i--)
            {
                if (section.Animations[i] is not T anim || !predicate(anim))
                    continue;

                Color startColor = pin(anim.StartColor, anim);
                Color endColor = pin(anim.EndColor, anim);
                if (startColor.ToArgb() == endColor.ToArgb())
                {
                    section.Animations.RemoveAt(i);
                    continue;
                }

                T newAnim = (T)anim.Clone();
                newAnim.StartColor = startColor;
                newAnim.EndColor = endColor;
                section.Animations[i] = newAnim;
            }
        }

        /// <summary>
        /// Replaces the RGB of <paramref name="color"/> and keeps its alpha
        /// </summary>
        protected static Color PinRgb(Color color, Color rgb)
        {
            return color.IsEmpty || rgb.IsEmpty ? rgb : Color.FromArgb(color.A, rgb.R, rgb.G, rgb.B);
        }

        /// <summary>
        /// Replaces the alpha of <paramref name="color"/> and keeps its RGB
        /// </summary>
        protected static Color PinAlpha(Color color, int alpha)
        {
            return color.IsEmpty ? color : ColorUtil.ChangeAlpha(color, alpha);
        }

        /// <summary>
        /// The shadows that \4c/\4a change (the outline goes with \3c/\3a when it's not a box)
        /// </summary>
        protected static bool IsShadowOf4c(AssTagContext context, ShadowType shadowType)
        {
            return shadowType != ShadowType.Glow || !context.Style.HasOutline || context.Style.HasOutlineBox;
        }
    }
}
