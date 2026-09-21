using UnityEngine;
using YARG.Gameplay.Player;

namespace YARG.Gameplay.Visuals
{
    public class ProGuitarShiftIndicatorElement : TrackElement<ProGuitarPlayer>
    {
        public ProGuitarShiftIndicator Indicator;

        public override double ElementTime => Indicator.Time;

        protected override void InitializeElement()
        {
            var cachedTransform = transform;
            cachedTransform.localScale = cachedTransform.localScale
                .WithX(Indicator.LeftSide ? -1f : 1f);
        }

        protected override void UpdateElement()
        {
        }

        protected override void HideElement()
        {
        }
    }
}
