# Tricky Towers 5 Players

Raises private online matches (Steam friend invites) in Tricky Towers from 4 to 5 players.

## Install (all 5 players)

1. Close the game.
2. In Steam: right-click Tricky Towers > Manage > Browse local files.
3. Extract everything from `TrickyTowers5P.zip` ([latest release](https://github.com/phmuni/tricky-multiplayer/releases/latest)) into that folder, next to `TrickyTowers.exe`.
4. Start the game from Steam. The first start takes a little longer.

To check that it loaded, open `BepInEx\LogOutput.log` and look for `5-player private matches enabled.`

## Play

Create a private online match and invite the other 4 through Steam. With 5 players in, the countdown
starts by itself. With 2 to 4 players the match starts once everyone is ready, which leaves time for the others to join.

## Uninstall

Delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `changelog.txt` and the `BepInEx` folder. No original game file is modified.

## Limits

- Every player in a 5-player match needs the same version of the mod. The mod does not check this: someone without it
  can still join a private lobby, and their game will break in a 5-player match.
- Public matchmaking and local multiplayer keep the original limit of 4.
- With 5 players each lane is 14 bricks wide instead of 16.
- In a cup, 5th place earns no medals (3/2/1/0/0).

## Build and test

Needs a .NET SDK and BepInEx 5 (x86).

    dotnet build src/FivePlayers.csproj -c Release -p:GameManaged=<game>/TrickyTowers_Data/Managed -p:BepInExCore=<BepInEx>/core
    dotnet build tests/Tests.csproj -c Release -p:GameManaged=<...> -p:BepInExCore=<...>

Run the resulting `Tests.exe` for the offline tests. `selftest` is a plugin that plays 5-player matches by itself inside
the game, writes the results to `BepInEx\LogOutput.log` and quits. Use it only in a separate copy of the game; never ship it.
