# Beat Saber Bingo

A Beat Saber mod for asynchronous team bingo, inspired by Trackmania Bingo.

Players join a room and pick a team. The board is an NxN grid of maps, and a team claims a tile by holding its top score. Beating another team's score steals the tile. The first team to hold a full row, column or diagonal wins.

Everyone plays on their own time: there is no shared song start, so a room can play across different schedules, and players can join a game already in progress.

## Features

- **Rooms** with a 4-character code, public or private, with 2 to 4 teams and a spectator slot. The host settings are remembered for the next room.
- **Boards** from 3x3 to 7x7, with an optional time limit and a grace period before a line can win.
- **Map sources:**
  - Random maps from BeatSaver, filtered by difficulty, notes per second, length, rating and leaderboard (ranked or not). Curated maps and maps that need other mods (Noodle, Chroma and so on) can be turned on or off.
  - A local playlist, if BeatSaberPlaylistsLib is installed.
- **Modifiers:** tiles can roll up to 3 game modifiers that don't conflict, plus Pro Mode. The tile forces them when you play it.
- **Hot Join:** players can join a running game, join only as spectators, or not join at all.
- **Scores:** a tile's details list every player's best score on it. With Fog of War on, players see only their own team's until the game ends.
- **Caster overlay:** a transparent web page for OBS that shows a room live (see [Casting a game](#casting-a-game)).
- **In-song info:** the tile's holder and the score to beat, with a mini-grid of the board.
- **Status window:** a small window in the menus shows your room while Bingo is closed. Press it to come back, or drag it somewhere else.
- **Fair scores:** scores are compared before modifiers and capped at the map's maximum, so percents match the game's own accuracy.
- **Rejoin** after a crash or a dropped connection, and host handover when the host is away.

## Compatibility

| | |
|---|---|
| Beat Saber | **1.40.8 and later** (tested on 1.40.8, 1.44.1 and 1.47.0). One DLL works on all of them. |
| BSIPA | ^4.3.0 |
| BeatSaberMarkupLanguage | ^1.12.0 |
| SiraUtil | ^3.1.0 |
| SongCore | ^3.14.0 |
| BeatSaberPlaylistsLib | Optional. Turns on the Playlist map source. |

The manifest lists `gameVersion` 1.40.8. Newer versions log a warning about that, which is harmless.

## Installing

1. Install the dependencies above, for example with BSManager or ModAssistant.
2. Copy `BeatSaberBingo.dll` into the game's `Plugins` folder.
3. Start the game and click **Bingo** in the main menu.

The mod connects to the public server by default (`wss://beat-saber-bingo.fly.dev/ws`).

Settings are saved in `UserData/Beat Saber Bingo.json`. Edit that file only while the game is closed.

## Casting a game

The overlay shows a room in a browser, without the game: the board, tile details with everyone's scores, teams, players, events and the clock.

1. The host opens **Show Room Code** in the game, presses **Copy Caster Link** and sends the link to the caster.
2. In OBS, add a **Browser** source with that link, 1920 wide and 1080 high. The background is transparent.
3. Right-click the source and choose **Interact**. Click a tile to see its details, a player in Teams to see the map they are playing, or a song title in Events. Drag a window by its header, and resize it by its sides and corners (the boards keep their shape). **A-** and **A+** change a window's text size, and the menu at the bottom left shows or hides windows. **Mini Board**, off at first, is the small colored board from the game. The headers and the menu disappear when the mouse stops.

OBS remembers the layout. The link works for one room, so a new room needs a new one.

Without a link, open `https://beat-saber-bingo.fly.dev/overlay/` and type the room code. With Fog of War on, that shows only what every team can see. **The caster link shows everything, so don't give it to players.**

## Privacy and safety

- All play goes through a dedicated server. Players never connect to each other, so a player's IP address is never shared with another player.
- Rooms live only in the server's memory and are gone when they close.
- The server validates and rate-limits every message.
- The caster overlay can only watch. It never receives players' platform ids.
- The server sends map hashes, never download addresses. The mod builds every BeatSaver download and cover address itself.

## Repository layout

| Folder | What it is |
|---|---|
| `BeatSaberBingo.Core/` | Game rules and the protocol (`netstandard2.0`, Unity-free). Board, claims, lines, rooms, map filters, modifiers. Runs on the server, and its files are compiled into the mod too. |
| `BeatSaberBingo/` | The mod (`net48`, BSIPA, SiraUtil, BSML). UI, connection, launching levels and judging runs. |
| `BeatSaberBingo.Server/` | The ASP.NET Core WebSocket server (`net10.0`). Rooms, limits, map picking from BeatSaver or a map list, and the caster overlay page (`wwwroot/overlay/`). |
| `tools/BeatSaberBingo.DevClient/` | A console client that acts as a fake player, and builds offline map lists. |
| `tools/BeatSaberBingo.RefCheck/` | Checks a built mod DLL against a game install for missing types and members. |
| `tests/BeatSaberBingo.Tests/` | xUnit tests: rules, protocol, server logic, and the real endpoint hosted in memory. |

**The server decides and the client reports.** Every rule (claims, steals, wins, board generation) runs in Core on the server. The mod only sends run results and shows the room the server sends back.

## Building

### Requirements

- .NET SDK 10 (for the server, tools and tests). It also builds the `net48` mod.
- A Beat Saber install with the dependencies above, for the mod's references.

### The mod

Tell the build where the game is. Create `BeatSaberBingo/BeatSaberBingo.csproj.user` (it is git-ignored):

```xml
<?xml version="1.0" encoding="utf-8"?>
<Project>
  <PropertyGroup>
    <BeatSaberDir>C:\Path\To\Beat Saber 1.40.8</BeatSaberDir>
    <!-- Optional: newer installs that also get the built DLL, separated by ; -->
    <ExtraGameDir>C:\Path\To\Beat Saber 1.44.1;C:\Path\To\Beat Saber 1.47.0</ExtraGameDir>
  </PropertyGroup>
</Project>
```

Build against 1.40.8, the oldest supported version: the DLL then runs on the newer ones too.

Instead of setting `BeatSaberDir`, you can put the game's `Beat Saber_Data/Managed`, `Libs` and `Plugins` folders in a `Refs/` folder at the repository root.

Then build:

```
dotnet build BeatSaberBingo/BeatSaberBingo.csproj -c Release
```

The build copies the DLL straight into the `Plugins` folder of `BeatSaberDir` and of each install in `ExtraGameDir`. **Close the game first**, or the copy fails on the locked DLL.

The version is kept in both `BeatSaberBingo/manifest.json` and `BeatSaberBingo/BeatSaberBingo.csproj`, and they must match (the build fails otherwise).

### Checking another game version

APIs that changed between game versions are reached by name, so a source build can miss a break (a field that became a property, for example). Check a built DLL against each install:

```
dotnet run --project tools/BeatSaberBingo.RefCheck -- <path to BeatSaberBingo.dll> <game folder>
```

Expected misses, all from the code that only runs on 1.40:

| Game | Misses |
|---|---|
| 1.40.8 | None |
| 1.44.1 | 1: the old `StartStandardLevel` |
| 1.47.0 | 5: the old `StartStandardLevel`, its types `StandardLevelScenesTransitionSetupDataSO` and `RecordingToolManager/SetupData`, `BeatmapLevel.GetColorScheme` and `BeatmapKey.beatmapCharacteristic` |

Names looked up at run time (`Gameplay/GameCompat.cs`, `Networking/PlatformAccount.cs`) are not checked, so also try the mod in the game.

## Running a development server

```
dotnet run --project BeatSaberBingo.Server
```

This serves `ws://localhost:7300/ws`, on localhost only. The listen address is `Urls` in `BeatSaberBingo.Server/appsettings.json`.

### Pointing the mod at it

With the game closed, edit `UserData/Beat Saber Bingo.json`:

```json
{
  "DeveloperMode": true,
  "DevServerUrl": "ws://localhost:7300/ws"
}
```

Developer Mode connects to `DevServerUrl` instead of the public server, and allows unencrypted `ws://` addresses. Set it back to `false` to play on the public server.

### Server settings

Limits and options live under `Bingo` in `appsettings.json` (`BingoServerOptions`). Any of them can be overridden on the command line, for example `--Bingo:MaxRooms=50`.

| Setting | Default | Meaning |
|---|---|---|
| `MaxConnections` / `MaxConnectionsPerAddress` | 500 / 8 | Open sockets |
| `MaxRooms` | 200 | Rooms open at once |
| `MaxMessageBytes` | 16 KiB | Largest message accepted |
| `MessagesPerSecond` / `MessageBurst` | 10 / 20 | Per-connection rate limit |
| `FailedJoinsPerMinute` | 10 | Wrong room codes or caster keys per address |
| `RoomsCreatedPerAddressPerMinute` | 5 | Room creation per address |
| `MaxWatchersPerRoom` | 20 | Caster overlays per room |
| `SeatGrace` | 10 min | How long a dropped player's seat is kept |
| `HostAwayLimit` | 1 min | When the host role moves to another player |
| `RoomIdle` / `MaxRoomAge` | 10 min / 12 h | When rooms close |
| `BeatSaverApiUrl` | `https://api.beatsaver.com` | BeatSaver API |
| `MapListPath` | empty | Use a local map list instead of BeatSaver |
| `ClientAddressHeader` | none | Header carrying the player's real address behind a proxy |

### Offline maps

The server picks maps from the real BeatSaver by default. To work offline, build a map list from the maps in a game install, then start the server with it:

```
dotnet run --project tools/BeatSaberBingo.DevClient -- maplist "C:\Path\To\Beat Saber" BeatSaberBingo.Server/maps.dev.json
dotnet run --project BeatSaberBingo.Server -- --Bingo:MapListPath=maps.dev.json
```

`maps.dev.json` is git-ignored. The server logs a warning while it uses a map list instead of BeatSaver.

BeatSaver caches searches by URL, so the same random search returns the same maps for a while. The server varies the page, not the query.

## Fake players: the dev client

The dev client is a console player for testing a room without a second headset:

```
dotnet run --project tools/BeatSaberBingo.DevClient -- --name Bot --join CODE --team 2
```

| Option | Meaning |
|---|---|
| `--url` | Server address (default: the local server). Use `wss://beat-saber-bingo.fly.dev/ws` for the public one. |
| `--name` | Player name. Each name gets its own player id. |
| `--id` | Set the player id directly. |
| `--join` | Room code to join at once. |
| `--team` | Team to pick, numbered from 1. |

Commands (`help` lists them):

```
create | join CODE | leave | public | private | rooms | team N|none
settings TEAMS SIZE [MINUTES|off] [GRACE] [yes|no|spectator]
kick PLAYERID | start | lobby | score TILE SCORE|PERCENT% | tiles | state | wait MS | quit
```

- `settings 2 3 off 1`: 2 teams, a 3x3 board, no time limit, a 1-minute grace period. `settings 2 3 off 0` turns grace off, so a line wins at once. The last argument sets Hot Join.
- `score 12 700000` submits a score on tile 12. `score 12 93.5%` scores a percent of the tile's maximum.
- `tiles` lists each tile's maximum score and modifiers.

To script a bot while it runs, feed it from a file and append lines to the file:

```
tail -f bot.txt | dotnet run --project tools/BeatSaberBingo.DevClient -- --name Bot
```

```
create
wait 1500
public
team 2
start
score 12 700000
```

Commands don't wait for the server's answer, so put a `wait` after `create`. A bot that hosts prints its room's caster link.

## Tests

```
dotnet test tests/BeatSaberBingo.Tests
```

Run them after any change to Core or the server.

## Protocol

Clients speak JSON over WebSocket to the server. After every change, the server sends a snapshot of the whole room, and clients replace their copy rather than applying deltas.

The protocol has a version number (`ProtocolCodec.Version` in Core, currently 4). A breaking change bumps it, and a mod with another version is told to update. A version bump needs the server and the mod released together. Adding an optional field doesn't need a bump.

## License

MIT. See [LICENSE](LICENSE).
