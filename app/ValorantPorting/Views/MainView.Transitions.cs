using System;

namespace ValorantPorting.Views;

/// <summary>
/// Page changes are a live slide handled by <see cref="Controls.StackedTabControl"/>: the page you
/// leave moves out while the new one moves in. The direction follows the sidebar, top to bottom, so
/// going down the list pushes content up and going back brings it down.
/// </summary>
public partial class MainView
{
    // Sidebar order: Home, Help, Assets, Studio (opened from Assets), Files, Queue, Blender, Settings, Diagnostics.
    private static readonly int[] SidebarOrder = [6, 5, 0, 8, 1, 7, 3, 4, 2];

    private void InitPageTransitions() => WorkspaceTabs.Rank = SidebarRank;

    private static int SidebarRank(int page) => Math.Max(0, Array.IndexOf(SidebarOrder, page));
}
