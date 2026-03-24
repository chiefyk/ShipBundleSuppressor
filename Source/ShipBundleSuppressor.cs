// ShipBundleSuppressor.cs
//
// Data sheets override UBE's Units and Tasks to replace all broken Ship-Bundle
// merchant vessel types with vanilla equivalents from campaign creation.
//
// The Harmony patches here add optional breach logging: if a broken SB type
// somehow slips through despite the data overrides, a warning is logged so the
// suppressor can be updated. Logging can be toggled in config.json.

using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UBOAT.Game;
using UBOAT.Game.Core.Serialization;
using UBOAT.Game.Sandbox;
using UnityEngine;

namespace ShipBundleSuppressor
{
    [NonSerializedInGameState]
    public class ModLoader : IUserMod
    {
        public void OnLoaded()
        {
            try
            {
                SuppressorConfig.Load();

                var harmony = new Harmony("com.yourname.shipbundlesuppressor");
                harmony.PatchAll(typeof(ModLoader).Assembly);

                Debug.Log("[ShipBundleSuppressor] *** LOADED ***");
                Debug.Log("[ShipBundleSuppressor] 223 SB production tasks zeroed (Sandbox.xlsx).");
                Debug.Log("[ShipBundleSuppressor] 83 SB convoy spawners disabled (Sandbox.xlsx).");
                Debug.Log("[ShipBundleSuppressor] 574 UBE production pool tasks retyped to vanilla (Sandbox.xlsx).");
                Debug.Log("[ShipBundleSuppressor] 6706 named UBE ships retyped to vanilla models (Entities.xlsx).");
                Debug.Log($"[ShipBundleSuppressor] Breach logging: {(SuppressorConfig.LogBreaches ? "ENABLED" : "DISABLED")} " +
                          $"(set \"logBreaches\" in config.json to change).");
            }
            catch (Exception e)
            {
                Debug.LogError("[ShipBundleSuppressor] Load FAILED:");
                Debug.LogException(e);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Config
    // -------------------------------------------------------------------------
    internal static class SuppressorConfig
    {
        internal static bool LogBreaches = true;

        static string ConfigPath =>
            Path.Combine(Application.persistentDataPath, "Mods", "ShipBundleSuppressor", "config.json");

        internal static void Load()
        {
            try
            {
                string path = ConfigPath;
                Debug.Log($"[ShipBundleSuppressor] Config path: {path}");

                if (!File.Exists(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path,
                        "{\n" +
                        "    // Set to false once you are confident no SB ships are slipping through.\n" +
                        "    // When true, a warning is logged every time a broken SB type is detected\n" +
                        "    // at spawn time (either on the map layer or entering 3D).\n" +
                        "    \"logBreaches\": true\n" +
                        "}\n");
                    Debug.Log("[ShipBundleSuppressor] config.json created with defaults.");
                    return;
                }

                string json = File.ReadAllText(path);
                LogBreaches = ReadBool(json, "logBreaches", LogBreaches);
                Debug.Log($"[ShipBundleSuppressor] Config loaded -- logBreaches={LogBreaches}");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ShipBundleSuppressor] Config load failed, using defaults: {ex.Message}");
            }
        }

        static bool ReadBool(string json, string key, bool fallback)
        {
            try
            {
                int ki = json.IndexOf($"\"{key}\"", StringComparison.OrdinalIgnoreCase);
                if (ki < 0) return fallback;
                int colon = json.IndexOf(':', ki);
                if (colon < 0) return fallback;
                int comma = json.IndexOf(',', colon);
                int brace = json.IndexOf('}', colon);
                int end = (comma >= 0 && comma < brace) ? comma : brace;
                string val = json.Substring(colon + 1, end - colon - 1).Trim().ToLower();
                if (val == "true")  return true;
                if (val == "false") return false;
                return fallback;
            }
            catch { return fallback; }
        }
    }

    // -------------------------------------------------------------------------
    // Breach detection
    // Logs a warning when a known broken Ship-Bundle type is detected at spawn
    // time, indicating the data sheet suppression missed a code path.
    // -------------------------------------------------------------------------
    internal static class BreachDetector
    {
        internal static readonly HashSet<string> BrokenTypes = new HashSet<string>
        {
            "Freighter 00", "Freighter 01", "Freighter 02", "Freighter 03",
            "Freighter 04", "Freighter 05", "Freighter 06", "Freighter 07",
            "Transport Ship", "Fishing Boat 01", "Fishing Boat 02", "Fishing-Boat",
            "Passenger Ship 01", "Passenger Ship 02", "Ocean Liner",
        };

        // IDs already checked on the map layer -- prevents log spam every tick.
        internal static readonly HashSet<int> MapChecked = new HashSet<int>();

        internal static void CheckGroup(SandboxMobileGroup g, string context)
        {
            if (!SuppressorConfig.LogBreaches) return;
            foreach (var entity in g.Entities)
            {
                if (entity.Blueprint == null) continue;
                string typeName = entity.Blueprint.Type?.Name ?? "";
                if (BrokenTypes.Contains(typeName))
                {
                    Debug.LogWarning(
                        $"[ShipBundleSuppressor] *** BREACH {context} *** " +
                        $"\"{g.Name}\" contains broken SB type \"{typeName}\" " +
                        $"-- update Entities.xlsx to redirect this type.");
                    break;
                }
            }
        }
    }

    // -------------------------------------------------------------------------
    // Patch 1: Map layer -- fires on first UpdateGroup tick per group.
    // Catches convoys assembled on the map before they ever reach 3D.
    // -------------------------------------------------------------------------
    [HarmonyPatch(typeof(SandboxMobileGroup), "UpdateGroup")]
    static class Patch_MapLayerBreachDetect
    {
        [HarmonyPostfix]
        static void Postfix(SandboxMobileGroup __instance)
        {
            if (!SuppressorConfig.LogBreaches) return;
            if (__instance.SpawnState != SpawnState.NotSpawned) return;
            if (__instance.Escapers) return;
            if (__instance is SandboxPlayerWolfpack) return;

            int id = __instance.GetInstanceID();
            if (BreachDetector.MapChecked.Contains(id)) return;
            if (__instance.Entities.Count == 0) return;

            BreachDetector.MapChecked.Add(id);
            BreachDetector.CheckGroup(__instance, "(map layer)");
        }
    }

    // -------------------------------------------------------------------------
    // Patch 2: 3D spawn -- fires when a group enters the encounter layer.
    // -------------------------------------------------------------------------
    [HarmonyPatch(typeof(SandboxGroup), "Spawn")]
    static class Patch_SpawnBreachDetect
    {
        [HarmonyPostfix]
        static void Postfix(SandboxGroup __instance)
        {
            if (!SuppressorConfig.LogBreaches) return;
            if (__instance is SandboxPlayerWolfpack) return;
            var g = __instance as SandboxMobileGroup;
            if (g == null || g.Escapers) return;
            BreachDetector.CheckGroup(g, "(3D spawn)");
        }
    }

    // -------------------------------------------------------------------------
    // Cleanup -- clear map-check cache when a group is destroyed.
    // -------------------------------------------------------------------------
    [HarmonyPatch(typeof(SandboxMobileGroup), "OnDestroy")]
    static class Patch_CleanupOnDestroy
    {
        [HarmonyPostfix]
        static void Postfix(SandboxMobileGroup __instance) =>
            BreachDetector.MapChecked.Remove(__instance.GetInstanceID());
    }
}
