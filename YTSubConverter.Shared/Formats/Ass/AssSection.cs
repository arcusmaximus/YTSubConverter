using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using YTSubConverter.Shared.Animations;

namespace YTSubConverter.Shared.Formats.Ass
{
    public enum AssKaraokeTag
    {
        /// <summary>\k: the syllable changes color at once</summary>
        Normal,

        /// <summary>\kf or \K: the syllable fills up during its duration</summary>
        Fill,

        /// <summary>\ko: like \k, but the syllable has no outline before it's sung</summary>
        Outline
    }

    public class AssSection : Section
    {
        public AssSection()
        {
        }

        public AssSection(string text)
            : base(text)
        {
        }

        public AssSection(Section section)
            : base(section)
        {
        }

        public Color SecondaryColor
        {
            get;
            set;
        }

        public float Blur
        {
            get;
            set;
        }

        public Color CurrentWordForeColor
        {
            get;
            set;
        }

        public Color CurrentWordOutlineColor
        {
            get;
            set;
        }

        public Color CurrentWordShadowColor
        {
            get;
            set;
        }

        public TimeSpan Duration
        {
            get;
            set;
        }

        /// <summary>
        /// Which karaoke tag (\k, \kf/\K or \ko) gave this section its duration
        /// </summary>
        public AssKaraokeTag KaraokeTag
        {
            get;
            set;
        }

        public List<Animation> Animations { get; } = [];

        public override object Clone()
        {
            return new AssSection(this);
        }

        protected override void Assign(Section section)
        {
            base.Assign(section);
            if (section is not AssSection assSection)
                return;

            SecondaryColor = assSection.SecondaryColor;
            Blur = assSection.Blur;
            CurrentWordForeColor = assSection.CurrentWordForeColor;
            CurrentWordOutlineColor = assSection.CurrentWordOutlineColor;
            CurrentWordShadowColor = assSection.CurrentWordShadowColor;
            Duration = assSection.Duration;
            KaraokeTag = assSection.KaraokeTag;
            Animations.Clear();
            Animations.AddRange(assSection.Animations.Select(a => (Animation)a.Clone()));
        }
    }
}
