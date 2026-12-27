using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace TrickyTowers5P.SelfTest
{
    [BepInPlugin("trickytowers.fiveplayers.selftest", "5 Players self-test", "1.0.0")]
    [BepInDependency(Plugin.Guid)]
    public class SelfTest : BaseUnityPlugin
    {
        private static int _errors;
        private static AutoBuildGameTypeController _match;
        private string _out;
        private int _failed;

        private void Awake()
        {
            _out = Path.Combine(Paths.GameRootPath, "selftest");
            Directory.CreateDirectory(_out);
            Application.runInBackground = true;
            Application.logMessageReceived += (message, stack, type) =>
            {
                if (type == LogType.Exception || type == LogType.Error)
                {
                    _errors++;
                    Logger.LogError("UNITY " + type + ": " + message + "\n" + stack);
                }
            };
            new Harmony("trickytowers.fiveplayers.selftest").Patch(
                AccessTools.GetDeclaredConstructors(typeof(AutoBuildGameTypeController))[0],
                new HarmonyMethod(typeof(SelfTest), nameof(UseFiveTowers)),
                new HarmonyMethod(typeof(SelfTest), nameof(KeepMatch)));
            new Harmony("trickytowers.fiveplayers.selftest").Patch(
                AccessTools.GetDeclaredConstructors(typeof(LocalMultiplayerGameTypeController))[0],
                null, new HarmonyMethod(typeof(SelfTest), nameof(KeepLocalMatch)));
            // The game has four local users. Online matches never need a 5th one: every PC has a single local player.
            new Harmony("trickytowers.fiveplayers.selftest").Patch(
                AccessTools.Method(typeof(PCUserManager), "GetUserByControllerId"),
                null, new HarmonyMethod(typeof(SelfTest), nameof(LendUser)));
            StartCoroutine(Guarded(Run()));
        }

        private static void UseFiveTowers(ref int numberOfInstances)
        {
            numberOfInstances = 5;
        }

        private static void KeepMatch(AutoBuildGameTypeController __instance)
        {
            _match = __instance;
        }

        private static LocalMultiplayerGameTypeController _localMatch;

        private static void KeepLocalMatch(LocalMultiplayerGameTypeController __instance)
        {
            _localMatch = __instance;
        }

        private static void LendUser(PCUserManager __instance, ref IUser __result)
        {
            if (__result == null) __result = __instance.currentUser;
        }

        private void Check(string name, bool ok, string detail = "")
        {
            Logger.LogMessage((ok ? "PASS " : "FAIL ") + name + " " + detail);
            if (!ok) _failed++;
        }

        private IEnumerator Guarded(IEnumerator body)
        {
            while (true)
            {
                object current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception e)
                {
                    Check("no exception in self-test", false, e.ToString());
                    break;
                }
                yield return current;
            }
            Logger.LogMessage("DONE failed=" + _failed + " unityErrors=" + _errors);
            // BepInEx flushes its log every two seconds.
            yield return new WaitForSecondsRealtime(2.5f);
            Application.Quit();
        }

        private object Shot(string name)
        {
            Application.CaptureScreenshot(Path.Combine(_out, name + ".png"));
            return new WaitForSecondsRealtime(0.5f);
        }

        private IEnumerator Run()
        {
            float deadline = Time.realtimeSinceStartup + 40f;
            while (Singleton<StateManager>.instance.state != "START" && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Check("game reached the title screen", Singleton<StateManager>.instance.state == "START");
            AudioListener.volume = 0f;
            var patched = Harmony.GetAllPatchedMethods()
                .Where(m => Harmony.GetPatchInfo(m).Owners.Contains(Plugin.Guid)).ToList();
            Check("all 15 methods patched in the real game", patched.Count == 15, patched.Count.ToString());
            yield return new WaitForSecondsRealtime(1.5f);

            // SELFTEST_PART lets two game copies run different halves at the same time.
            string only = Environment.GetEnvironmentVariable("SELFTEST_PART");
            var parts = new List<IEnumerator>();
            if (only != "modes") parts.AddRange(new[] { Match(), Wind(), LobbyRules(), Lobby() });
            if (only != "ui") parts.Add(Modes());
            foreach (IEnumerator part in parts)
            {
                while (part.MoveNext()) yield return part.Current;
            }
        }

        private IEnumerator Match()
        {
            var type = Singleton<GameTypeAndModeManager>.instance.GetSelectModelById<GameTypeModel>("AUTO_BUILD");
            var world = (WorldModel)type.worlds[0];
            Singleton<StateManager>.instance.ChangeState("GAME", new GameSetupData
            {
                gameType = type,
                world = world,
                gameMode = (GameModeModel)world.gameModes[0],
                inputs = new[] { "CONTROLLER_1" }
            });
            float deadline = Time.realtimeSinceStartup + 20f;
            while (_match == null && Time.realtimeSinceStartup < deadline) yield return null;
            Check("5-tower match created", _match != null);
            yield return new WaitForSecondsRealtime(3f);

            var games = (Dictionary<string, AbstractGameController>)
                AccessTools.Field(typeof(AbstractGameTypeController), "_gameControllers").GetValue(_match);
            Check("5 game controllers", games.Count == 5, games.Count.ToString());
            Camera[] cameras = Camera.allCameras.Where(c => c.name == "TowerCamera").OrderBy(c => c.rect.x).ToArray();
            Check("5 tower cameras", cameras.Length == 5, cameras.Length.ToString());
            Check("every tower camera draws a real layer", cameras.All(c => c.cullingMask > 0));
            for (int i = 0; i < cameras.Length; i++)
            {
                Logger.LogMessage("camera " + i + " rect=" + cameras[i].rect + " x=" + cameras[i].transform.position.x
                    + " mask=" + cameras[i].cullingMask);
            }
            float[] foregrounds = Camera.allCameras.Where(c => c.name == "TowerForeGroundCamera")
                .Select(c => c.depth).ToArray();
            Check("tower foregrounds are drawn before the full-screen foreground",
                foregrounds.Length == 5 && foregrounds.Max() < CameraDepths.RACE_FOREGROUND, foregrounds.Max().ToString());
            yield return new WaitForSecondsRealtime(9f);
            yield return Shot("ai-match");
            foreach (AbstractGameController game in games.Values)
            {
                int bricks = game.gameModel.GetDataModel<DataModelInt>("BRICK_COUNT").value;
                float height = game.gameModel.GetDataModel<TowerHeightModel>("TOWER_HEIGHT").value;
                Check("tower " + game.id + " is being built", bricks > 0, "bricks=" + bricks + " height=" + height);
            }

            var rank = new DataModelInt();
            var holder = new GameObject("RankTest");
            var view = new WizardRankView(rank, holder);
            foreach (int value in new[] { 4, 5, 1 }) rank.value = value;
            Check("rank label accepts 5th place", true);
            view.Cleanup();
            Destroy(holder);
        }

        /// <summary>The real race, survival and puzzle modes with five local inputs.</summary>
        private IEnumerator Modes()
        {
            var type = Singleton<GameTypeAndModeManager>.instance.GetGameTypeModelByType("MULTIPLAYER_LOCAL");
            Singleton<ExplanationManager>.instance.explanationsEnabled = false;
            foreach (string worldType in new[] { "RACE", "SURVIVAL", "PUZZLE" })
            {
                GameModeModel mode = type.GetGameModesByWorldAndGameModeType(worldType, "NORMAL")[0];
                GameTypeFlowModel flow =
                    Singleton<GameTypeAndModeManager>.instance.GetGameTypeFlowModelById("QUICK_MATCH");
                int errorsBefore = _errors;
                Singleton<StateManager>.instance.ChangeState("GAME", new GameSetupData
                {
                    gameType = type,
                    world = mode.parentWorld,
                    gameMode = mode,
                    gameModes = new List<GameModeModel> { mode },
                    selectedWorld = worldType,
                    selectedType = "NORMAL",
                    gameTypeFlowModel = flow,
                    gameTypeFlow = flow.factory.CreateController(type.type),
                    inputs = new[] { "CONTROLLER_1", "CONTROLLER_2", "CONTROLLER_3", "CONTROLLER_4", "KEYBOARD" },
                    wizardIds = new[] { 0, 1, 2, 3, 0 },
                    brickPacks = Enumerable.Repeat("_DEFAULT_PACK", 5).ToArray()
                });
                yield return new WaitForSecondsRealtime(2f);
                Time.timeScale = 3f;
                yield return new WaitForSecondsRealtime(9f);

                object state = Singleton<StateManager>.instance.state;
                Check(worldType + ": match is running", (string)state == "GAME", state.ToString());
                AbstractGameController[] games = _localMatch == null ? new AbstractGameController[0]
                    : ((Dictionary<string, AbstractGameController>)AccessTools.Field(
                        typeof(AbstractGameTypeController), "_gameControllers").GetValue(_localMatch)).Values.ToArray();
                Check(worldType + ": 5 towers", games.Length == 5, games.Length.ToString());
                for (int i = 0; i < games.Length; i++)
                {
                    DataModelInt rank = games[i].gameModel.GetDataModel<DataModelInt>("MATCH_RANK");
                    Logger.LogMessage(worldType + " tower " + i + " state=" + games[i].stateMachine.state + " bricks="
                        + games[i].gameModel.GetDataModel<DataModelInt>("BRICK_COUNT").value + " rank=" + rank.value);
                }
                yield return Shot("mode-" + worldType);
                Check(worldType + ": every tower got bricks", games.All(
                    g => g.gameModel.GetDataModel<DataModelInt>("BRICK_COUNT").value > 0));
                if (worldType == "SURVIVAL")
                {
                    Time.timeScale = 1f;
                    foreach (int loser in new[] { 4, 2, 0, 3 })
                    {
                        games[loser].gameModel.GetDataModel<DataModelInt>("HEALTH").value = 0;
                        yield return new WaitForSecondsRealtime(0.7f);
                    }
                    int[] ranks = games.Select(
                        g => g.gameModel.GetDataModel<DataModelInt>("MATCH_RANK").value).ToArray();
                    string shown = string.Join(",", ranks.Select(r => r.ToString()).ToArray());
                    Check("SURVIVAL: elimination order gives ranks 3,1,4,2,5", shown == "3,1,4,2,5", shown);
                    yield return new WaitForSecondsRealtime(1f);
                    yield return Shot("mode-SURVIVAL-end");
                }
                Check(worldType + ": no Unity errors", _errors == errorsBefore, (_errors - errorsBefore).ToString());
                Time.timeScale = 1f;
                _localMatch = null;
                Singleton<StateManager>.instance.ChangeState("MAIN_MENU");
                yield return new WaitForSecondsRealtime(2f);
            }
        }

        /// <summary>An overhanging brick of the left neighbour must not take the wind of a tower in a 5-player match.</summary>
        private IEnumerator Wind()
        {
            const float y = 500f;
            var own = Box("own", "Tower3", 0f, y);
            var neighbour = Box("neighbour", "Tower2", -7f, y);
            yield return new WaitForFixedUpdate();
            foreach (int players in new[] { 4, 5 })
            {
                Rules.MatchPlayers = players;
                RaycastHit2D hit = (RaycastHit2D)AccessTools.Method(typeof(Plugin).Assembly.GetType(
                    "TrickyTowers5P.WindPatch"), "Raycast").Invoke(null,
                    new object[] { new Vector2(-10f, y), Vector2.right, 20f, own });
                string expected = players == 5 ? "own" : "neighbour";
                Check("wind with " + players + " players hits " + expected,
                    hit.collider != null && hit.collider.name == expected);
            }
            Destroy(own);
            Destroy(neighbour);
        }

        private static GameObject Box(string name, string layer, float x, float y)
        {
            var box = new GameObject(name) { layer = LayerMask.NameToLayer(layer) };
            box.transform.position = new Vector3(x, y);
            box.AddComponent<BoxCollider2D>();
            return box;
        }

        private static bool _private;
        private static float _timerStarted;

        private static bool FakePrivate(ref bool __result)
        {
            __result = _private;
            return false;
        }

        private static bool Skip()
        {
            return false;
        }

        private static bool RecordTimer(float time)
        {
            _timerStarted = time;
            return false;
        }

        /// <summary>Slot count and automatic start for each way into a lobby, without touching Steam.</summary>
        private IEnumerator LobbyRules()
        {
            var harmony = new Harmony("trickytowers.fiveplayers.selftest");
            harmony.Patch(AccessTools.PropertyGetter(typeof(NetManager), "inPrivateSession"),
                new HarmonyMethod(typeof(SelfTest), nameof(FakePrivate)));
            Type controllerType = typeof(OnlineLobbyStateController);
            harmony.Patch(AccessTools.Method(controllerType, "_SetAutoStartTimer"),
                new HarmonyMethod(typeof(SelfTest), nameof(RecordTimer)));
            foreach (string method in new[] { "_UpdateBackPrompt", "_SetAllowReady", "_SetLocked" })
            {
                harmony.Patch(AccessTools.Method(controllerType, method),
                    new HarmonyMethod(typeof(SelfTest), nameof(Skip)));
            }

            // name, invite mode, flag left by the previous session, real flag once connected, players, slots
            var cases = new[]
            {
                new object[] { "public after a private session", GameSetupData.InviteMode.NONE, true, false, 0, 4 },
                new object[] { "public, invited by a friend", GameSetupData.InviteMode.INVITEE, false, false, 2, 4 },
                new object[] { "private host", GameSetupData.InviteMode.INVITER, false, true, 1, 5 },
                new object[] { "private, invited by a friend", GameSetupData.InviteMode.INVITEE, false, true, 4, 5 },
                new object[] { "private, back from a match", GameSetupData.InviteMode.INVITEE, true, true, 5, 5 }
            };
            foreach (object[] c in cases)
            {
                UnityEngine.SceneManagement.SceneManager.LoadScene("OnlineLobby");
                yield return new WaitForSecondsRealtime(1f);
                int count = (int)c[4];
                NetPlayer.players = FakePlayers(count);
                _private = (bool)c[2];
                var lobby = NewLobby((GameSetupData.InviteMode)c[1]);
                List<OnlinePlayerSlotComponent> slots = Slots(lobby);
                Check("lobby, " + c[0] + ": 4 slots before connecting", slots.Count == 4, slots.Count.ToString());
                float[] before = SlotPositions();
                _private = (bool)c[3];
                lobby.SetConnected(true);
                Check("lobby, " + c[0] + ": " + c[5] + " slots", slots.Count == (int)c[5]
                    && SlotPositions().Length == (int)c[5], slots.Count + " / " + SlotPositions().Length);
                Check("lobby, " + c[0] + ": every player has a slot",
                    slots.Count(s => s.player != null) == count);
                Check("lobby, " + c[0] + ": one wizard per player", SlotObjects().Count(
                    o => o.transform.Find("CharacterPanel/ItemContainer").childCount > 0) == count);

                _private = false;
                if (count < 5)
                {
                    lobby.SetConnected(false);
                    lobby.SetConnected(true);
                    float[] after = SlotPositions();
                    Check("lobby, " + c[0] + ": moved to a public match restores 4 slots", slots.Count == 4
                        && after.Length == 4 && !after.Where((x, i) => Mathf.Abs(x - before[i]) > 0.01f).Any());
                }
                lobby.Cleanup();
                foreach (NetPlayer player in NetPlayer.players.ToArray()) Destroy(player.gameObject);
                NetPlayer.players = new List<NetPlayer>();
            }

            foreach (int count in new[] { 4, 5 })
            {
                foreach (bool isPrivate in new[] { false, true })
                {
                    if (count == 5 && !isPrivate) continue;
                    UnityEngine.SceneManagement.SceneManager.LoadScene("OnlineLobby");
                    yield return new WaitForSecondsRealtime(1f);
                    NetPlayer.players = FakePlayers(count);
                    _private = isPrivate;
                    var lobby = NewLobby(GameSetupData.InviteMode.INVITER);
                    object controller = System.Runtime.Serialization.FormatterServices
                        .GetUninitializedObject(controllerType);
                    AccessTools.Field(controllerType, "_onlineLobbyComponent").SetValue(controller, lobby);
                    AccessTools.Field(controllerType, "_gameSetup").SetValue(controller,
                        new GameSetupData { privateGame = isPrivate });
                    _timerStarted = -1f;
                    AccessTools.Method(controllerType, "_HandleStatusChange").Invoke(controller, null);
                    bool waits = isPrivate && count == 4;
                    Check((isPrivate ? "private" : "public") + " lobby with " + count + " players "
                        + (waits ? "waits for the 5th" : "starts in 10 s"),
                        waits ? _timerStarted < 0f : _timerStarted == 10f, _timerStarted.ToString());
                    lobby.Cleanup();
                    foreach (NetPlayer player in NetPlayer.players.ToArray()) Destroy(player.gameObject);
                    NetPlayer.players = new List<NetPlayer>();
                }
            }
            _private = true;
        }

        private static OnlineLobbyComponent NewLobby(GameSetupData.InviteMode mode)
        {
            return new OnlineLobbyComponent(new[] { "KEYBOARD" }, new Dictionary<int, int>(),
                new Dictionary<int, string>(), new GameSetupData { inviteMode = mode });
        }

        private static List<OnlinePlayerSlotComponent> Slots(OnlineLobbyComponent lobby)
        {
            return (List<OnlinePlayerSlotComponent>)
                AccessTools.Field(typeof(OnlineLobbyComponent), "_playerSlots").GetValue(lobby);
        }

        private static GameObject[] SlotObjects()
        {
            return Enumerable.Range(1, 6).Select(i => GameObject.Find("OnlinePlayerSlot" + i))
                .Where(o => o != null).ToArray();
        }

        private static float[] SlotPositions()
        {
            return SlotObjects().Select(o => o.transform.localPosition.x).ToArray();
        }

        private static List<NetPlayer> FakePlayers(int count)
        {
            var players = new List<NetPlayer>();
            for (int i = 0; i < count; i++)
            {
                NetPlayer player = Singleton<ResourceManager>.instance.InstantiateByName("NET_PLAYER_OBJECT")
                    .GetComponent<NetPlayer>();
                AccessTools.Field(typeof(NetPlayer), "_username").SetValue(player, "Player " + (i + 1));
                AccessTools.Field(typeof(NetPlayer), "_wizardId").SetValue(player, i % 4);
                AccessTools.Field(typeof(NetPlayer), "_brickPackId").SetValue(player, "_DEFAULT_PACK");
                players.Add(player);
            }
            return players;
        }

        private IEnumerator Lobby()
        {
            UnityEngine.SceneManagement.SceneManager.LoadScene("OnlineLobby");
            var backdrop = new GameObject("Backdrop").AddComponent<Camera>();
            backdrop.cullingMask = 0;
            backdrop.depth = -100f;
            backdrop.clearFlags = CameraClearFlags.SolidColor;
            DontDestroyOnLoad(backdrop.gameObject);
            yield return new WaitForSecondsRealtime(2f);
            NetPlayer.players = new List<NetPlayer>();
            var lobby = NewLobby(GameSetupData.InviteMode.INVITER);
            lobby.SetConnected(true);
            List<OnlinePlayerSlotComponent> slots = Slots(lobby);
            Check("lobby has 5 slots", slots.Count == 5, slots.Count.ToString());

            List<NetPlayer> players = FakePlayers(5);
            for (int i = 0; i < 4; i++) slots[i].player = players[i];
            yield return new WaitForSecondsRealtime(1.5f);
            yield return Shot("lobby-4-of-5");
            slots[4].player = players[4];
            yield return new WaitForSecondsRealtime(1.5f);
            yield return Shot("lobby-full");

            // OnlineLobbyComponent names players after their network id, which is 0 for all of these.
            for (int i = 0; i < players.Count; i++) AccessTools.Field(typeof(NetPlayer), "_id").SetValue(players[i], "P" + i);
            List<NetPlayerAtStartup> startup = players.Select(p => new NetPlayerAtStartup(p)).ToList();
            List<PlayerRankStruct> ranks = players.Select((p, i) => new PlayerRankStruct(p, i + 1)).ToList();
            var results = new LevelUpdatePopup(startup, ranks[4], ranks, -1, 0, 0, false);
            results.Open();
            yield return new WaitForSecondsRealtime(3f);
            yield return Shot("results");
            results.Cleanup();

            var mode = Singleton<GameTypeAndModeManager>.instance.GetGameTypeModelByType("MULTIPLAYER_LOCAL")
                .GetGameModesByWorldAndGameModeType("RACE", "NORMAL")[0];
            var overview = new GameInfoPopup(mode, startup);
            overview.Open();
            yield return new WaitForSecondsRealtime(1f);
            yield return Shot("overview");
            overview.Cleanup();

            var cup = new Dictionary<string, List<PlayerMatchResult>>();
            for (int i = 0; i < 5; i++)
            {
                cup["P" + i] = new List<PlayerMatchResult>
                {
                    new PlayerMatchResult(i + 1, "EASY"), new PlayerMatchResult(5 - i, "EASY")
                };
            }
            var cupPopup = new TournamentResultsPopup(startup, cup.Keys.ToList(), cup, 9, "ONLINE",
                new List<int> { 0, 1, 2, 3, 0 }, null, false);
            cupPopup.Open();
            yield return new WaitForSecondsRealtime(7f);
            yield return Shot("cup");
            cupPopup.Cleanup();
        }
    }
}
