using YTSubConverter.Shared.Animations;

namespace YTSubConverter.Shared.Formats.Ass.Tags
{
    internal class AssSecondaryColorTagHandler : AssTagHandlerBase
    {
        public override string Tag => "2c";

        public override bool AffectsWholeLine => false;

        public override void Handle(AssTagContext context, string arg)
        {
            context.Section.SecondaryColor = !string.IsNullOrEmpty(arg) ? ParseColor(arg, context.Section.SecondaryColor.A) : context.Style.SecondaryColor;
            PinAnimations<SecondaryColorAnimation>(context.Section, a => true, (c, a) => PinRgb(c, context.Section.SecondaryColor));
        }
    }
}
