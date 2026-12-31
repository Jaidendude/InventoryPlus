// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using FrooxEngine;
using HarmonyLib;

namespace InventoryPlus;

/// <summary>
/// Hides tabs on the dash: the old inventory, if you no longer want to see it, and our Sync tab. Only the button goes; the screen behind it stays,
/// because "Save to inventory" in the hand menu needs the old one. The buttons are never saved, so without this mod everything is back.
/// </summary>
internal static class Tabs
{
    private static AccessTools.FieldRef<RadiantDash, Dictionary<RadiantDashScreen, RadiantDashButton>>? _buttons;
    public static SyncScreen? Sync;

    /// <summary>False if the game changed too much for this; nothing is hidden then.</summary>
    public static bool Active => _buttons != null;

    public static void Patch(Harmony harmony)
    {
        var buttons = AccessTools.FieldRefAccess<RadiantDash, Dictionary<RadiantDashScreen, RadiantDashButton>>("_screenButtons");
        harmony.Patch(AccessTools.Method(typeof(RadiantDash), "UpdateScreens") ?? throw new MissingMethodException("UpdateScreens"), postfix: new HarmonyMethod(typeof(Tabs), nameof(Updated)));
        harmony.Patch(AccessTools.Method(typeof(UserspaceRadiantDash), "OpenInventoryAtPath") ?? throw new MissingMethodException("OpenInventoryAtPath"), prefix: new HarmonyMethod(typeof(Tabs), nameof(OpenAt)));
        _buttons = buttons;
    }

    private static void Updated(RadiantDash __instance)
    {
        try { Arrange(__instance); } catch (Exception e) { InventoryPlus.Problem("Could not hide a tab", e); }
    }

    public static bool Hidden(RadiantDashScreen screen) =>
        screen is LegacyRadiantScreenWrapper<InventoryBrowser> ? InventoryPlus.Get(InventoryPlus.HideOldTab) : Sync?.Is(screen) == true && !InventoryPlus.Get(InventoryPlus.SyncTab);

    /// <summary>Shows and hides the buttons as the settings say. A hidden tab is never left open.</summary>
    public static void Arrange(RadiantDash dash)
    {
        if (_buttons == null || InventoryPlus.Screen is not { } ours || !ours.BelongsTo(dash)) return;
        foreach (var (screen, button) in _buttons(dash))
        {
            if (button.IsRemoved || screen.IsRemoved) continue;
            bool show = !Hidden(screen);
            if (button.Slot.ActiveSelf != show) button.Slot.ActiveSelf = show;
        }
        if (dash.CurrentScreen.Target is { } now && Hidden(now)) ours.Open();
    }

    /// <summary>The game opens the inventory at a folder (the photo settings do that): on our page if the old one is hidden.</summary>
    private static bool OpenAt(string path)
    {
        try
        {
            if (!InventoryPlus.Get(InventoryPlus.HideOldTab) || InventoryPlus.Screen is not { Alive: true } ours) return true;
            ours.OpenPath(path);
            return false;
        }
        catch (Exception e) { InventoryPlus.Problem("Could not open a folder", e); return true; }
    }
}
