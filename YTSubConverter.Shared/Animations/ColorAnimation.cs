using System;
using System.Drawing;

namespace YTSubConverter.Shared.Animations
{
    /// <summary>
    /// Which part of the color a <see cref="ColorAnimation"/> changes. In libass, a \t that changes a color
    /// and a \t that changes an alpha are independent: one doesn't overwrite the other.
    /// </summary>
    public enum ColorChannel
    {
        All,
        Rgb,
        Alpha
    }

    public abstract class ColorAnimation : Animation
    {
        protected ColorAnimation(DateTime startTime, Color startColor, DateTime endTime, Color endColor, float acceleration)
            : base(startTime, endTime, acceleration)
        {
            StartColor = startColor;
            EndColor = endColor;
        }

        public Color StartColor
        {
            get;
            set;
        }

        public Color EndColor
        {
            get;
            set;
        }

        public ColorChannel Channel
        {
            get;
            set;
        }

        public override bool AffectsPast => false;

        protected Color GetColor(float t)
        {
            return Interpolate(StartColor, EndColor, t);
        }

        /// <summary>
        /// Returns the color at point <paramref name="t"/>, starting from the <paramref name="current"/> color:
        /// only the animation's channel changes.
        /// </summary>
        protected Color Blend(Color current, float t)
        {
            Color color = GetColor(t);
            if (Channel == ColorChannel.All || current.IsEmpty)
                return color;

            if (Channel == ColorChannel.Rgb)
                return Color.FromArgb(current.A, color.R, color.G, color.B);

            return Color.FromArgb(color.A, current.R, current.G, current.B);
        }
    }
}
