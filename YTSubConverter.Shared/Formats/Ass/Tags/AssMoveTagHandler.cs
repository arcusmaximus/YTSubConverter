using System;
using System.Collections.Generic;
using System.Drawing;
using YTSubConverter.Shared.Animations;

namespace YTSubConverter.Shared.Formats.Ass.Tags
{
    internal class AssMoveTagHandler : AssTagHandlerBase
    {
        public override string Tag => "move";

        public override bool AffectsWholeLine => true;

        public override string WholeLineGroup => "pos";

        public override void Handle(AssTagContext context, string arg)
        {
            List<float> args = ParseFloatList(arg);
            if (args == null || args.Count < 4)
                return;

            AssLine line = context.Line;
            PointF startPos = new(args[0], args[1]);
            PointF endPos = new(args[2], args[3]);

            DateTime startTime = line.Start;
            DateTime endTime = line.End;
            // As in libass/VSFilter, \move(x1,y1,x2,y2,0,0) (both times zero or negative) moves during the whole line
            if (args.Count >= 6 && !(args[4] <= 0 && args[5] <= 0))
            {
                startTime = line.Start.AddMilliseconds(args[4]);
                endTime = line.Start.AddMilliseconds(args[5]);
            }

            if (endTime > startTime)
                line.Animations.Add(new MoveAnimation(startTime, startPos, endTime, endPos));
        }
    }
}
