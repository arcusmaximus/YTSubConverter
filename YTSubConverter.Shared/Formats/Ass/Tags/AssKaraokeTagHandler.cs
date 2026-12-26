using System;

namespace YTSubConverter.Shared.Formats.Ass.Tags
{
    internal class AssKaraokeTagHandler : AssTagHandlerBase
    {
        private readonly string _tag;
        private readonly AssKaraokeTag _karaokeTag;

        public AssKaraokeTagHandler()
            : this("k", AssKaraokeTag.Normal)
        {
        }

        public AssKaraokeTagHandler(string tag, AssKaraokeTag karaokeTag)
        {
            _tag = tag;
            _karaokeTag = karaokeTag;
        }

        public override string Tag => _tag;

        public override bool AffectsWholeLine => false;

        public override void Handle(AssTagContext context, string arg)
        {
            int.TryParse(arg, out int centiSeconds);
            context.Section.Duration = TimeSpan.FromMilliseconds(centiSeconds * 10);
            context.Section.KaraokeTag = _karaokeTag;
        }
    }
}
