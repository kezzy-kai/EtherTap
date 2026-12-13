using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace EtherTap;

public partial class PreviewTip : ToolTip
{
    public PreviewTip()
    {
        InitializeComponent();
        CustomPopupPlacementCallback = (popup, target, _) =>
        {
            var left = (target.Width - popup.Width) / 2;
            return
            [
                new CustomPopupPlacement(new Point(left, -popup.Height - 6), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(left, target.Height + 6), PopupPrimaryAxis.Horizontal)
            ];
        };
    }
}
