using System;
using System.Collections.Generic;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Features.Library;

namespace AuroraWinUI.Features.Shell;

public sealed partial class MainWindow
{
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_XBUTTONUP = 0x020C;
    private const int WM_APPCOMMAND = 0x0319;
    private const int APPCOMMAND_BROWSER_BACKWARD = 1;
    private const int APPCOMMAND_BROWSER_FORWARD = 2;
    private const int MaxHistoryEntries = 64;
    private const int MaxCachedAlbums = 4;
    private const int MaxCachedCollections = 4;
    private const long SideButtonDedupMs = 240;

    private long _lastBackInputTick;
    private long _lastForwardInputTick;
    private bool _restoringHistory;
    private readonly Dictionary<string, AuroraWinUI.Features.Library.CollectionView> _collectionCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AuroraWinUI.Features.Library.AlbumView> _albumCache = new(StringComparer.Ordinal);

    private void InstallBackButtonInput()
    {
        // Single root-level pointer handler catches XButton1/XButton2 inside the WinUI content tree
        // and marks the routed event handled so no bubbling control can trigger a second navigation.
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(GlobalPointerPressed), true);
    }

    private void GlobalPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            var kind = e.GetCurrentPoint(Root).Properties.PointerUpdateKind;
            if (kind == PointerUpdateKind.XButton1Pressed)
            {
                e.Handled = true;
                HandleBackInput();
            }
            else if (kind == PointerUpdateKind.XButton2Pressed)
            {
                e.Handled = true;
                HandleForwardInput();
            }
        }
        catch
        {
            // Pointer properties are not available for every synthetic pointer.
        }
    }

    /// <summary>
    /// Synchronous arrival-time dedup gate shared by WndProc and PointerPressed so one physical
    /// side-button press can never double-pop even when UI layout takes longer than the dedup window.
    /// </summary>
    private bool TryReserveBackInput()
    {
        var now = Environment.TickCount64;
        if (now - _lastBackInputTick < SideButtonDedupMs) return false;
        _lastBackInputTick = now;
        return true;
    }

    private bool TryReserveForwardInput()
    {
        var now = Environment.TickCount64;
        if (now - _lastForwardInputTick < SideButtonDedupMs) return false;
        _lastForwardInputTick = now;
        return true;
    }

    private void HandleBackInput()
    {
        if (!TryReserveBackInput()) return;
        GoBack();
    }

    private void HandleForwardInput()
    {
        if (!TryReserveForwardInput()) return;
        GoForward();
    }

    /// <summary>Close the topmost flyout/menu before navigating the page.</summary>
    private bool TryDismissTopmostPopup()
    {
        try
        {
            var xamlRoot = Root.XamlRoot;
            if (xamlRoot is null) return false;
            var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot);
            if (popups.Count == 0) return false;
            popups[popups.Count - 1].IsOpen = false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ClearHistoryForCapacity()
    {
        if (_history.Count <= MaxHistoryEntries) return;
        var remove = _history.Count - MaxHistoryEntries;
        _history.RemoveRange(0, remove);
        _historyIndex -= remove;
        if (_historyIndex < 0) _historyIndex = 0;
    }
}
