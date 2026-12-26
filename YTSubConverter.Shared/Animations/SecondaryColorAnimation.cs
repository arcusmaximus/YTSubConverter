using System;
using System.Drawing;
using YTSubConverter.Shared.Formats.Ass;

namespace YTSubConverter.Shared.Animations
{
    public class SecondaryColorAnimation : ColorAnimation
    {
        public SecondaryColorAnimation(DateTime startTime, Color startColor, DateTime endTime, Color endColor, float acceleration)
            : base(startTime, startColor, endTime, endColor, acceleration)
        {
        }

        public override void Apply(AssLine line, AssSection section, float t)
        {
            section.SecondaryColor = Blend(section.SecondaryColor, t);
        }

        public override object Clone()
        {
            return new SecondaryColorAnimation(StartTime, StartColor, EndTime, EndColor, Acceleration) { Channel = Channel };
        }
    }
}
