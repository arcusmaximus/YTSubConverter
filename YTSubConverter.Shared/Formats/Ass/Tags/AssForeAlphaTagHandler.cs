using YTSubConverter.Shared.Animations;
using YTSubConverter.Shared.Util;

namespace YTSubConverter.Shared.Formats.Ass.Tags
{
    internal class AssForeAlphaTagHandler : AssTagHandlerBase
    {
        public override string Tag => "1a";

        public override bool AffectsWholeLine => false;

        public override void Handle(AssTagContext context, string arg)
        {
            int alpha = !string.IsNullOrEmpty(arg) ? 255 - (ParseHex(arg) & 255) : context.Style.PrimaryColor.A;
            context.Section.ForeColor = ColorUtil.ChangeAlpha(context.Section.ForeColor, alpha);
            PinAnimations<ForeColorAnimation>(context.Section, a => true, (c, a) => PinAlpha(c, alpha));
        }
    }
}
