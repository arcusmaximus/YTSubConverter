using System;
using System.Drawing;
using YTSubConverter.Shared.Formats.Ass;

namespace YTSubConverter.Shared.Animations
{
    public class ShadowColorAnimation : ColorAnimation
    {
        public ShadowColorAnimation(ShadowType shadowType, DateTime startTime, Color startColor, DateTime endTime, Color endColor, float acceleration)
            : base(startTime, startColor, endTime, endColor, acceleration)
        {
            ShadowType = shadowType;
        }

        public ShadowType ShadowType
        {
            get;
        }

        public override void Apply(AssLine line, AssSection section, float t)
        {
            section.ShadowColors.TryGetValue(ShadowType, out Color current);
            section.ShadowColors[ShadowType] = Blend(current, t);
        }

        public override object Clone()
        {
            return new ShadowColorAnimation(ShadowType, StartTime, StartColor, EndTime, EndColor, Acceleration) { Channel = Channel };
        }
    }
}
