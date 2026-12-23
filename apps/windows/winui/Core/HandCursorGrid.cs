using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace Aurora.WinUI.Controls;

/// <summary>
/// Completely transparent, template-free Grid hotspot that displays the system hand cursor on hover
/// with zero background fill, zero hover tint, zero border, and zero focus rectangle.
/// </summary>
public sealed class HandCursorGrid : Grid
{
    public HandCursorGrid()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
    }
}
