using System.Windows.Forms;

namespace DeckPad;

/// <summary>
/// Stops the mouse wheel from changing a drop-down list or the brightness slider that happens to be under the
/// pointer while scrolling. That also covers the deck's own scroll knob, which sends real wheel turns.
/// The wheel scrolls the panel around the control instead. An opened drop-down list still scrolls normally.
/// </summary>
internal sealed class WheelGuard : IMessageFilter
{
    const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E;

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != WM_MOUSEWHEEL && m.Msg != WM_MOUSEHWHEEL) return false;
        var c = Control.FromChildHandle(m.HWnd);
        if (c?.Parent is UpDownBase) c = c.Parent;   // a number box's text part and arrows are windows of their own
        bool guarded = (c is ComboBox box && !box.DroppedDown) || c is TrackBar || c is NumericUpDown;
        if (!guarded) return false;

        for (var p = c.Parent; p != null; p = p.Parent)
        {
            if (p is ScrollableControl sc && sc.AutoScroll && (sc.VerticalScroll.Visible || sc.HorizontalScroll.Visible))
            {
                Native.SendMessage(p.Handle, m.Msg, m.WParam, m.LParam);   // scroll the page the control sits on
                break;
            }
        }
        return true;   // the control itself never sees the wheel
    }
}
