// SPDX-License-Identifier: GPL-3.0-only. Additional term (keep the credit): see NOTICE.md. https://github.com/Jaidendude/InventoryPlus
using Elements.Core;
using FrooxEngine;
using HarmonyLib;
using ResoniteModLoader;

namespace InventoryPlus;

/// <summary>
/// A second inventory screen on the dash: folder tree, one or two folders side by side, tiles or list, sorting, search, and moving, ordering and renaming items and folders.
/// Also a Sync tab and an exit screen that says what is still uploading, adapted from SyncMonitor and SyncDetails by Josey.
/// </summary>
public class InventoryPlus : ResoniteMod
{
    public override string Name => "Inventory Plus";
    public override string Author => "Jaidendude, Josey";    // Josey: SyncMonitor and SyncDetails, now the Sync tab and the exit screen
    public override string Version => "1.0.0-rc.2";

    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<bool> ListView = new("ListView", "Show items as a list instead of picture tiles", () => false);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<Sort> SortBy = new("SortBy", "Order of the items", () => Sort.OldestFirst);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<bool> SearchEverything = new("SearchEverything", "Search the whole inventory instead of the open folder", () => false);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<int> TileSize = new("TileSize", "Size of folders and picture tiles, 1 (small) to 5 (large)", () => 3);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<int> ListSize = new("ListSize", "Size of folders and rows in the list, 1 (small) to 5 (large)", () => 3);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<FolderOrder> FoldersBy = new("FoldersBy", "Order of the folders", () => FolderOrder.AtoZ);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<SharedPlace> SharedFolders = new("SharedFolders", "Where linked (shared) folders go", () => SharedPlace.Bottom);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<string> MyFolderOrder = new("MyFolderOrder", "The folder order made by dragging (up to version 0.4)", () => "", internalAccessOnly: true);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<bool> TwoFolders = new("TwoFolders", "Show two folders side by side instead of the folder list and one folder", () => false);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<bool> OrderInAccount = new("OrderInAccount", "Keep my own order of items and folders in my account too, so that it is the same on every PC", () => true);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<bool> HideOldTab = new("HideOldTab", "Hide the old inventory tab on the dash", () => false);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<bool> SyncTab = new("SyncTab", "Show the Sync tab on the dash: uploads and storage (by Josey)", () => true);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<bool> ExitDetails = new("ExitDetails", "Show what is still uploading on the exit screen (by Josey)", () => true);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<int> ExitQueued = new("ExitQueued", "How many waiting items the exit screen lists", () => 6);
    [AutoRegisterConfigKey] internal static readonly ModConfigurationKey<bool> ExitLog = new("ExitLog", "Also write what is uploaded while closing to the log", () => true);

    internal static ModConfiguration? Config;
    internal static InventoryScreen? Screen;

    public override void OnEngineInit()
    {
        Config = GetConfiguration();
        var harmony = new Harmony("Jaidendude.InventoryPlus");
        harmony.PatchAll(typeof(InventoryPlus).Assembly);
        Msg("Inventory screen ready.");

        // The rest stands on its own: if a game update breaks one of these, only that one is missing
        Extra("hiding tabs", null, () => Tabs.Patch(harmony));
        Extra("waiting for your changes when closing", null, () => ExitWait.Patch(harmony));
        Extra("the exit screen", "SyncDetails", () => global::InventoryPlus.ExitDetails.Patch(harmony));
        bool follows = false;
        Extra("following the uploads", null, () => { SyncData.Patch(harmony); follows = true; });
        if (follows) Extra("the Sync tab", "SyncMonitor", () => _sync = true);
        if (Config != null) Config.OnThisConfigurationChanged += e => { if (e.Key == HideOldTab || e.Key == SyncTab || e.Key == OrderInAccount) Screen?.SettingChanged(); };
    }

    private static bool _sync;

    /// <summary>"Other" is the mod this part was made from: if that is installed too, ours stays out of its way.</summary>
    private static void Extra(string what, string? other, Action start)
    {
        if (other != null && ModLoader.Mods().Any(m => m.Name == other)) { Msg($"{other} is installed, so {what} is left to it."); return; }
        try { start(); } catch (Exception e) { Problem("Not available: " + what, e); }
    }

    internal static T Get<T>(ModConfigurationKey<T> key) => Config == null ? default! : Config.GetValue(key)!;

    internal static void Set<T>(ModConfigurationKey<T> key, T value)
    {
        if (Config == null || Equals(Config.GetValue(key), value)) return;
        Config.Set(key, value);
        Config.Save();
    }

    internal static void Note(string what) => Msg(what);
    internal static void Problem(string what, Exception e) => Warn(what + ": " + e);

    // The dash is either made new (SetupDefaults) or loaded from the account (OnLoading). Our screen is never saved with it.
    [HarmonyPatch(typeof(UserspaceScreensManager))]
    internal static class DashPatch
    {
        [HarmonyPostfix, HarmonyPatch("SetupDefaults")]
        private static void Made(UserspaceScreensManager __instance) => Add(__instance);

        [HarmonyPostfix, HarmonyPatch("OnLoading")]
        private static void Loaded(UserspaceScreensManager __instance, LoadControl control) => control.OnLoaded(__instance, () => Add(__instance), 2000);

        private static void Add(UserspaceScreensManager manager)
        {
            try
            {
                if (manager.World != Userspace.UserspaceWorld) return;
                var dash = manager.Slot.GetComponentInParents<RadiantDash>();
                if (dash == null || (Screen != null && Screen.BelongsTo(dash))) return;
                Screen = new InventoryScreen(dash);
            }
            catch (Exception e) { Problem("Could not add the screen", e); return; }
            if (!_sync) return;
            try { Tabs.Sync = new SyncScreen(Screen.Dash); } catch (Exception e) { Tabs.Sync = null; Problem("Could not add the Sync tab", e); }
        }
    }

    // Grabbing on our page picks up an item instead of nothing
    [HarmonyPatch(typeof(FrooxEngine.UIX.Canvas), nameof(FrooxEngine.UIX.Canvas.TryGrab))]
    internal static class GrabPatch
    {
        private static void Postfix(FrooxEngine.UIX.Canvas __instance, Component grabber, ref IGrabbable __result)
        {
            if (__result != null || Screen?.Owns(__instance) != true) return;
            try { __result = Screen.TakeHold(grabber)!; } catch (Exception e) { Problem("Could not pick up an item", e); }
        }
    }

    // What takes a while to save must not end up in a folder that was moved or deleted meanwhile
    [HarmonyPatch(typeof(RecordDirectory), nameof(RecordDirectory.AddItem))]
    internal static class AddPatch
    {
        private static bool Prefix(RecordDirectory __instance, string name, Uri objectData, Uri thumbnail, IEnumerable<string> tags, ref FrooxEngine.Store.Record __result)
        {
            RecordDirectory now;
            try { now = Library.Newest(__instance); } catch (Exception e) { Problem("Could not look for the folder", e); return true; }
            if (now == __instance) return true;
            Msg($"'{name}' was being saved into {__instance.ChildRecordPath}, which is {now.ChildRecordPath} now");
            __result = now.AddItem(name, objectData, thumbnail, tags);
            return false;
        }

        private static void Postfix(FrooxEngine.Store.Record __result) { if (__result != null) { Changes.SavedHere[__result.RecordId] = __result.Path; Changes.Fresh[__result.RecordId] = true; } }
    }

    // The old screen rebuilds itself for every record that is saved. For ours it is told once, at the end.
    [HarmonyPatch(typeof(InventoryBrowser), "RecordManager_RecordSaved")]
    internal static class SavedPatch
    {
        private static bool Prefix(FrooxEngine.Store.Record record) => !Changes.Saving.ContainsKey(record.RecordId);
    }
}
