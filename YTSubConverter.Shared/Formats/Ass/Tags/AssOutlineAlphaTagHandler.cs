using YTSubConverter.Shared.Animations;
using YTSubConverter.Shared.Util;

namespace YTSubConverter.Shared.Formats.Ass.Tags
{
    internal class AssOutlineAlphaTagHandler : AssTagHandlerBase
    {
        public override string Tag => "3a";

        public override bool AffectsWholeLine => false;

        public override void Handle(AssTagContext context, string arg)
        {
            if (!context.Style.HasOutline)
                return;

            int alpha = !string.IsNullOrEmpty(arg) ? 255 - (ParseHex(arg) & 255) : context.Style.OutlineColor.A;

            if (context.Style.OutlineIsBox)
            {
                context.Section.BackColor = ColorUtil.ChangeAlpha(context.Section.BackColor, alpha);
                PinAnimations<BackColorAnimation>(context.Section, a => true, (c, a) => PinAlpha(c, alpha));
            }
            else
            {
                context.Section.ShadowColors[ShadowType.Glow] = ColorUtil.ChangeAlpha(context.Section.ShadowColors[ShadowType.Glow], alpha);
                PinAnimations<ShadowColorAnimation>(context.Section, a => a.ShadowType == ShadowType.Glow, (c, a) => PinAlpha(c, alpha));
            }
        }
    }
}
