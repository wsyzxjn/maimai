using UnityEngine.UI;

namespace Maimai.CrossPlatform.Launcher
{
    // Both orientations use the same uGUI sizing rules and the same live children.
    internal sealed class LauncherCardLayout : HorizontalOrVerticalLayoutGroup
    {
        internal bool Stacked { get; private set; } = true;

        internal void SetStacked(bool stacked)
        {
            if (Stacked == stacked)
                return;
            Stacked = stacked;
            childForceExpandHeight = !stacked;
            SetDirty();
        }

        public override void CalculateLayoutInputHorizontal()
        {
            base.CalculateLayoutInputHorizontal();
            CalcAlongAxis(0, Stacked);
        }

        public override void CalculateLayoutInputVertical() => CalcAlongAxis(1, Stacked);
        public override void SetLayoutHorizontal() => SetChildrenAlongAxis(0, Stacked);
        public override void SetLayoutVertical() => SetChildrenAlongAxis(1, Stacked);
    }
}
