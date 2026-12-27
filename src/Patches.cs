using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;

namespace TrickyTowers5P
{
    internal static class Il
    {
        /// <summary>Replaces every match and fails when the count is not the expected one (changed game version).</summary>
        public static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> code, MethodBase method,
            int expected, Func<List<CodeInstruction>, int, bool> match, Func<CodeInstruction[]> replacement)
        {
            var source = new List<CodeInstruction>(code);
            var result = new List<CodeInstruction>();
            int found = 0;
            for (int i = 0; i < source.Count; i++)
            {
                if (!match(source, i))
                {
                    result.Add(source[i]);
                    continue;
                }
                found++;
                CodeInstruction[] added = replacement();
                added[0].labels.AddRange(source[i].labels);
                added[0].blocks.AddRange(source[i].blocks);
                result.AddRange(added);
            }
            if (found != expected)
            {
                throw new InvalidOperationException(string.Format("{0}.{1}: expected {2} match(es), found {3}",
                    method.DeclaringType, method.Name, expected, found));
            }
            return result;
        }
    }

    // ---- Lobby and network limits ----

    [HarmonyPatch(typeof(SteamMatchingCreateSessionCommand), "_Execute")]
    internal static class SteamLobbySizePatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            return Il.Replace(code, original, 1,
                (c, i) => c[i].opcode == OpCodes.Ldc_I4_4 && i + 1 < c.Count && c[i + 1].opcode == OpCodes.Call
                    && ((MethodInfo)c[i + 1].operand).Name == "CreateLobby",
                () => new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldfld,
                        AccessTools.Field(typeof(SteamMatchingCreateSessionCommand), "_privateMatch")),
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Rules), nameof(Rules.LobbySize)))
                });
        }
    }

    [HarmonyPatch(typeof(NetConnectionManager), MethodType.Constructor)]
    internal static class ConnectionLimitPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            ConstructorInfo topology =
                AccessTools.Constructor(typeof(HostTopology), new[] { typeof(ConnectionConfig), typeof(int) });
            return Il.Replace(code, original, 1,
                (c, i) => c[i].opcode == OpCodes.Ldc_I4_4 && i + 1 < c.Count && c[i + 1].opcode == OpCodes.Newobj
                    && Equals(c[i + 1].operand, topology),
                () => new[] { new CodeInstruction(OpCodes.Ldc_I4, Rules.NetworkConnections) });
        }
    }

    /// <summary>"Lobby is full, start soon" must wait for the 5th player in private matches.</summary>
    [HarmonyPatch(typeof(OnlineLobbyStateController), "_HandleStatusChange")]
    internal static class LobbyFullPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            return Il.Replace(code, original, 1,
                (c, i) => c[i].opcode == OpCodes.Ldc_I4_4,
                () => new[]
                {
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Rules), nameof(Rules.CurrentLobbySize)))
                });
        }
    }

    /// <summary>
    /// The lobby scene has four player slots. Whether the lobby is private is only known once connected, and it can
    /// change in the same scene (a host who waits alone may be moved to a public match), so the 5th slot is added and
    /// removed on every connect.
    /// </summary>
    [HarmonyPatch(typeof(OnlineLobbyComponent), MethodType.Constructor, typeof(string[]), typeof(Dictionary<int, int>),
        typeof(Dictionary<int, string>), typeof(GameSetupData))]
    internal static class LobbySlotTemplatePatch
    {
        public const string SlotName = "OnlinePlayerSlot";

        public static GameObject Template;
        public static GameSetupData Setup;

        // Runs before the game fills the slots, so the copy is a clean one. Inactive objects are not found by the game.
        private static void Prefix(GameSetupData gameSetupData)
        {
            Transform last = GameObject.Find(SlotName + Rules.VanillaPlayers).transform;
            Template = UnityEngine.Object.Instantiate(last.gameObject, last.parent, false);
            Template.name = SlotName + "Template";
            Template.SetActive(false);
            Setup = gameSetupData;
        }
    }

    [HarmonyPatch(typeof(OnlineLobbyComponent), nameof(OnlineLobbyComponent.SetConnected))]
    internal static class LobbySlotPatch
    {
        private static void Postfix(OnlineLobbyComponent __instance, bool connected,
            List<OnlinePlayerSlotComponent> ____playerSlots, bool ____allowReady, bool ____locked)
        {
            int wanted = Rules.CurrentLobbySize();
            if (!connected || ____playerSlots.Count == wanted)
            {
                return;
            }
            string name = LobbySlotTemplatePatch.SlotName + Rules.ModdedPlayers;
            if (wanted == Rules.ModdedPlayers)
            {
                GameObject template = LobbySlotTemplatePatch.Template;
                GameObject added = UnityEngine.Object.Instantiate(template, template.transform.parent, false);
                added.name = name;
                added.SetActive(true);
                Arrange(added.transform);
                var slot = new OnlinePlayerSlotComponent(added, LobbySlotTemplatePatch.Setup);
                slot.back += (Action)Delegate.CreateDelegate(typeof(Action), __instance,
                    AccessTools.Method(typeof(OnlineLobbyComponent), "_HandleBack"));
                slot.allowReady = ____allowReady;
                slot.locked = ____locked;
                slot.SetConnected(true);
                ____playerSlots.Add(slot);
            }
            else
            {
                OnlinePlayerSlotComponent slot = ____playerSlots[Rules.VanillaPlayers];
                slot.player = null;
                slot.Cleanup();
                ____playerSlots.RemoveAt(Rules.VanillaPlayers);
                GameObject removed = GameObject.Find(name);
                removed.SetActive(false);
                UnityEngine.Object.Destroy(removed);
                Arrange(null);
            }
            AccessTools.Method(typeof(OnlineLobbyComponent), "_UpdateSlots").Invoke(__instance, null);
        }

        /// <summary>Spreads five slots over the width of the original four, or restores the four.</summary>
        private static void Arrange(Transform fifth)
        {
            const float shrink = (float)Rules.VanillaPlayers / Rules.ModdedPlayers;
            var slots = new List<Transform>();
            for (int i = 1; i <= Rules.VanillaPlayers; i++)
            {
                slots.Add(GameObject.Find(LobbySlotTemplatePatch.SlotName + i).transform);
            }
            float first = slots[0].localPosition.x;
            float spacing = (slots[slots.Count - 1].localPosition.x - first) / (slots.Count - 1);
            float left = first - spacing / 2f;
            float scale = fifth != null ? shrink : 1f / shrink;
            if (fifth != null)
            {
                slots.Add(fifth);
            }
            for (int i = 0; i < slots.Count; i++)
            {
                Vector3 position = slots[i].localPosition;
                position.x = left + (i + 0.5f) * spacing * scale;
                slots[i].localPosition = position;
                slots[i].localScale *= scale;
            }
        }
    }

    // ---- Match layout ----

    [HarmonyPatch(typeof(GamePositionHelper), nameof(GamePositionHelper.GetGamePosition))]
    internal static class LaneLayoutPatch
    {
        private static bool Prefix(int gameIndex, int gameCount, ref GamePositionStruct __result)
        {
            if (gameCount != Rules.ModdedPlayers)
            {
                return true;
            }
            float screen = GamePositionHelper.SCREEN_WIDTH_VISIBLE;
            Rules.Lane(screen, gameIndex, gameCount, out float x, out float width, out float worldX);
            __result = GamePositionHelper.ModifyGamePositionForRatio(new GamePositionStruct(
                new Rect(x / screen, 0f, width / screen, 1f), new Vector3(worldX, 0f), width));
            return false;
        }
    }

    [HarmonyPatch]
    internal static class TowerLayerPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(AbstractGameController), "Init");
            yield return AccessTools.Method(typeof(AbstractGameController), "Inject");
            yield return AccessTools.Method(typeof(AbstractGameTypeController), "_SetupGameController");
            yield return AccessTools.Method(typeof(TowerScenery), "Init");
            yield return AccessTools.GetDeclaredConstructors(typeof(MirrorCamera))[0];
        }

        private static int ExpectedCalls(MethodBase method)
        {
            return method.DeclaringType == typeof(TowerScenery) || method.Name == "Inject" ? 2 : 1;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            MethodInfo vanilla = AccessTools.Method(typeof(LayerMask), nameof(LayerMask.NameToLayer));
            return Il.Replace(code, original, ExpectedCalls(original),
                (c, i) => c[i].opcode == OpCodes.Call && Equals(c[i].operand, vanilla),
                () => new[]
                {
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Rules), nameof(Rules.NameToLayer)))
                });
        }
    }

    [HarmonyPatch(typeof(AbstractGameTypeController), "_SetupGameController")]
    internal static class MatchSizePatch
    {
        private static void Prefix(int gameCount)
        {
            Rules.MatchPlayers = gameCount;
        }
    }

    /// <summary>The 5th tower's foreground would share depth 90 with the full-screen foregrounds, in undefined order.</summary>
    [HarmonyPatch(typeof(AbstractGameController), "Init")]
    internal static class ForegroundDepthPatch
    {
        private static void Postfix(int gameIndex, MirrorCamera ____foregroundCamera)
        {
            if (gameIndex == Rules.ModdedPlayers - 1)
            {
                ____foregroundCamera.depth = CameraDepths.RACE_FOREGROUND - 1;
            }
        }
    }

    /// <summary>Wind is a ray that starts beside the tower. With narrower lanes it would often hit the neighbour first.</summary>
    [HarmonyPatch(typeof(WindController), nameof(WindController.FixedUpdate))]
    internal static class WindPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            MethodInfo vanilla = AccessTools.Method(typeof(Physics2D), nameof(Physics2D.Raycast),
                new[] { typeof(Vector2), typeof(Vector2), typeof(float) });
            return Il.Replace(code, original, 1,
                (c, i) => c[i].opcode == OpCodes.Call && Equals(c[i].operand, vanilla),
                () => new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(typeof(WindController), "_container")),
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(WindPatch), nameof(Raycast)))
                });
        }

        public static RaycastHit2D Raycast(Vector2 origin, Vector2 direction, float distance, GameObject tower)
        {
            return Rules.MatchPlayers == Rules.ModdedPlayers
                ? Physics2D.Raycast(origin, direction, distance, 1 << tower.layer)
                : Physics2D.Raycast(origin, direction, distance);
        }
    }

    // ---- Ranking and results ----

    /// <summary>The in-game rank label throws for anything above 4th.</summary>
    [HarmonyPatch(typeof(WizardRankView), "_HandleValueChanged")]
    internal static class RankLabelPatch
    {
        private static bool Prefix(int newValue, Animator ____animation, TextMeshPro ____labelNumber,
            TextMeshPro ____labelText, MeshRenderer ____numberRenderer, MeshRenderer ____textRenderer,
            Material[] ____numberMaterials, Material[] ____textMaterials)
        {
            if (newValue != Rules.ModdedPlayers)
            {
                return true;
            }
            ____animation.SetTrigger("NewRank");
            ____labelNumber.text = newValue.ToString();
            ____labelText.text = "TH";
            ____numberRenderer.material = ____numberMaterials[Rules.VanillaPlayers - 1];
            ____textRenderer.material = ____textMaterials[Rules.VanillaPlayers - 1];
            return false;
        }
    }

    [HarmonyPatch(typeof(CupMatchFlowController), "_GetMedalCount")]
    internal static class CupScorePatch
    {
        private static bool Prefix(List<PlayerMatchResult> playerMatchResults, ref int __result)
        {
            __result = 0;
            foreach (PlayerMatchResult result in playerMatchResults)
            {
                __result += Rules.Medals(result.rank);
            }
            return false;
        }
    }

    /// <summary>The end-of-match list has a fixed height sized for four rows.</summary>
    [HarmonyPatch(typeof(LevelUpdatePopup), "_PlaceItem")]
    internal static class ResultRowPatch
    {
        private static void Postfix(PlayerRankItem item, List<NetPlayerAtStartup> ____playersAtStartup)
        {
            if (____playersAtStartup.Count <= Rules.VanillaPlayers)
            {
                return;
            }
            float shrink = (float)Rules.VanillaPlayers / ____playersAtStartup.Count;
            var row = item.skin.GetComponent<RectTransform>();
            row.anchoredPosition *= shrink;
            row.localScale *= shrink;
        }
    }
}
