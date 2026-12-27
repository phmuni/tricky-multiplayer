using UnityEngine;

namespace TrickyTowers5P
{
    /// <summary>Player limits, lane layout and scoring used by the patches.</summary>
    public static class Rules
    {
        public const int VanillaPlayers = 4;
        public const int ModdedPlayers = 5;

        // One spare slot per player, so a quick leave/rejoin is not refused while the old connection times out.
        public const int NetworkConnections = 8;

        // A 5-player lane is 14 bricks wide, against 16 in a 4-player match.
        private const float LaneWidth = 14f;

        // The wizard floats past the right edge of its lane and is clipped at the screen border without this margin.
        private const float SideMargin = 1.4f;

        /// <summary>Number of towers in the current match.</summary>
        public static int MatchPlayers;

        /// <summary>Public matches stay at 4 so that players without the mod are unaffected.</summary>
        public static int LobbySize(bool privateMatch)
        {
            return privateMatch ? ModdedPlayers : VanillaPlayers;
        }

        public static int CurrentLobbySize()
        {
            return LobbySize(MonoBehaviourSingleton<NetManager>.exists
                && MonoBehaviourSingleton<NetManager>.instance.inPrivateSession);
        }

        /// <summary>Medals for a match rank: 3, 2, 1, 0 as in the base game, and 0 (not -1) for 5th.</summary>
        public static int Medals(int rank)
        {
            return rank < VanillaPlayers ? VanillaPlayers - rank : 0;
        }

        /// <summary>
        /// The game only ships physics/render layers for four towers. The 5th tower reuses those of the 1st:
        /// they sit at opposite screen edges, so neither their cameras nor their bricks ever meet.
        /// </summary>
        public static string LayerName(string name)
        {
            switch (name)
            {
                case "Tower5": return "Tower1";
                case "TowerBackground5": return "TowerBackground1";
                case "TowerForeground5": return "TowerForeground1";
                default: return name;
            }
        }

        public static int NameToLayer(string name)
        {
            return LayerMask.NameToLayer(LayerName(name));
        }

        /// <summary>Spreads fixed-width lanes over the screen, where GamePositionHelper would make them too narrow.</summary>
        public static void Lane(float screenWidth, int index, int count, out float x, out float width, out float worldX)
        {
            width = LaneWidth;
            float pitch = (screenWidth - 2f * SideMargin - width) / (count - 1);
            x = SideMargin + index * pitch;
            worldX = x + width / 2f - screenWidth / 2f;
        }
    }
}
