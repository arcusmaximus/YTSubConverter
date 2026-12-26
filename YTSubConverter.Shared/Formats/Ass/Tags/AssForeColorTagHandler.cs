using YTSubConverter.Shared.Animations;

namespace YTSubConverter.Shared.Formats.Ass.Tags
{
    internal class AssForeColorTagHandler : AssTagHandlerBase
    {
        public AssForeColorTagHandler(string tag)
        {
            Tag = tag;
        }

        public override string Tag
        {
            get;
        }

        public override bool AffectsWholeLine => false;

        public override void Handle(AssTagContext context, string arg)
        {
            context.Section.ForeColor = !string.IsNullOrEmpty(arg) ? ParseColor(arg, context.Section.ForeColor.A) : context.Style.PrimaryColor;
            PinAnimations<ForeColorAnimation>(context.Section, a => true, (c, a) => PinRgb(c, context.Section.ForeColor));
        }
    }
}
