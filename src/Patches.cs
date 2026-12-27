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

    /// <summary>The lobby scene has four player slots; clone one and spread the five over the same width.</summary>
    [HarmonyPatch(typeof(OnlineLobbyComponent), MethodType.Constructor, typeof(string[]), typeof(Dictionary<int, int>),
        typeof(Dictionary<int, string>), typeof(GameSetupData))]
    internal static class LobbySlotPatch
    {
        private const string SlotName = "OnlinePlayerSlot";

        private static void Prefix(GameSetupData gameSetupData)
        {
            if (gameSetupData.inviteMode != GameSetupData.InviteMode.NONE
                || Rules.CurrentLobbySize() == Rules.ModdedPlayers)
            {
                AddFifthSlot();
            }
        }

        public static void AddFifthSlot()
        {
            if (GameObject.Find(SlotName + Rules.ModdedPlayers) != null)
            {
                return;
            }
            var slots = new List<Transform>();
            for (int i = 1; i <= Rules.VanillaPlayers; i++)
            {
                slots.Add(GameObject.Find(SlotName + i).transform);
            }
            Transform last = slots[slots.Count - 1];
            GameObject added = UnityEngine.Object.Instantiate(last.gameObject, last.parent, false);
            added.name = SlotName + Rules.ModdedPlayers;
            float first = slots[0].localPosition.x;
            float spacing = (last.localPosition.x - first) / (slots.Count - 1);
            slots.Add(added.transform);

            const float shrink = (float)Rules.VanillaPlayers / Rules.ModdedPlayers;
            float left = first - spacing / 2f;
            for (int i = 0; i < slots.Count; i++)
            {
                Vector3 position = slots[i].localPosition;
                position.x = left + (i + 0.5f) * spacing * shrink;
                slots[i].localPosition = position;
                slots[i].localScale *= shrink;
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
