using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;

// A pretend player for testing alone. Example:
//   dotnet run --project tools/BeatSaberBingo.DevClient -- --name Bot --join ABC2 --team 1
// Then type commands (help lists them).

if (args.Length > 0 && args[0] == "maplist")
{
    if (args.Length < 3)
    {
        Console.WriteLine("Usage: maplist GAME_FOLDER OUTPUT_FILE");
        return 1;
    }
    return MapListMaker.Run(args[1], args[2]);
}

string url = "ws://localhost:7300/ws", name = "Dev Bot", id = null, join = null, team = null;
for (int i = 0; i + 1 < args.Length; i += 2)
{
    switch (args[i])
    {
        case "--url": url = args[i + 1]; break;
        case "--name": name = args[i + 1]; break;
        case "--id": id = args[i + 1]; break;
        case "--join": join = args[i + 1]; break;
        case "--team": team = args[i + 1]; break;
        default: Console.WriteLine($"Unknown option {args[i]}"); return 1;
    }
}
id ??= "dev-" + name.ToLowerInvariant().Replace(' ', '-');

using var socket = new ClientWebSocket();
try
{
    await socket.ConnectAsync(new Uri(url), CancellationToken.None);
}
catch (Exception e)
{
    Console.WriteLine($"Could not connect to {url}: {e.Message}\nIs the server running?");
    return 1;
}
Console.WriteLine($"Connected to {url} as {name} ({id}). Type help for commands.");

var sendLock = new SemaphoreSlim(1, 1);
async Task Send(object payload)
{
    await sendLock.WaitAsync();
    try { await socket.SendAsync(Encoding.UTF8.GetBytes(ProtocolCodec.Encode(payload)), WebSocketMessageType.Text, true, CancellationToken.None); }
    finally { sendLock.Release(); }
}

RoomSnapshot room = null;
string casterLink = null;
var receiving = Task.Run(async () =>
{
    var buffer = new byte[64 * 1024];
    while (socket.State == WebSocketState.Open)
    {
        int count = 0;
        WebSocketReceiveResult result;
        try
        {
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, count, buffer.Length - count), CancellationToken.None);
                count += result.Count;
            } while (!result.EndOfMessage && result.MessageType != WebSocketMessageType.Close);
        }
        catch (WebSocketException) { break; }
        if (result.MessageType == WebSocketMessageType.Close)
        {
            Console.WriteLine($"<< server closed: {socket.CloseStatus} {socket.CloseStatusDescription}");
            break;
        }
        if (!ProtocolCodec.TryDecode(Encoding.UTF8.GetString(buffer, 0, count), out var payload, out var error))
        {
            Console.WriteLine($"<< undecodable frame ({error})");
            continue;
        }
        switch (payload)
        {
            case WelcomeMessage w: Console.WriteLine($"<< welcome {w.PlayerId}"); break;
            case RoomMessage r:
                room = r.Room;
                foreach (var e in r.Events) Console.WriteLine($"<< {Describe(e)}");
                Console.WriteLine($"   {Summary(room)}");
                string link = CasterLink.For(url, room.Code, r.CasterKey);
                if (link != null && link != casterLink) Console.WriteLine($"   caster link: {link}");
                casterLink = link;
                break;
            case LeftRoomMessage l: room = null; Console.WriteLine($"<< left room ({l.Reason})"); break;
            case ScoreResultMessage s: Console.WriteLine($"<< score on tile {s.Tile}: {s.Claim}"); break;
            case RoomListMessage list:
                Console.WriteLine($"<< {list.Rooms.Count} public room(s)");
                foreach (var r in list.Rooms) Console.WriteLine($"   {r.Code} {r.HostName} {r.Phase} {r.Players}/{r.MaxPlayers} {r.GridSize}x{r.GridSize} {r.TeamCount} teams, hot join {r.HotJoin}");
                break;
            case ErrorMessage e: Console.WriteLine($"<< error {e.Code}: {e.Message}"); break;
            default: Console.WriteLine($"<< {payload.GetType().Name}"); break;
        }
    }
});

await Send(new HelloMessage { PlayerId = id, Name = name, Platform = "dev", ModVersion = "devclient" });
if (join != null)
{
    await Send(new JoinRoomMessage { Code = join });
    if (team != null) await Send(new SetTeamMessage { Team = ParseTeam(team) });
}

while (socket.State == WebSocketState.Open)
{
    var line = await Task.Run(Console.ReadLine);
    if (line == null) break;
    var parts = line.Trim('﻿').Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length == 0) continue;
    try
    {
        switch (parts[0].ToLowerInvariant())
        {
            case "help":
                Console.WriteLine("create | join CODE | leave | public | private | rooms | team N|none | settings TEAMS SIZE [MINUTES|off] [GRACE] [yes|no|spectator] | kick PLAYERID | start | lobby | score TILE SCORE|PERCENT% | play TILE|off | fog on|off | tiles | state | wait MS | quit");
                Console.WriteLine("Teams are numbered from 1, as in the game. GRACE: minutes before a line can win (0 = off, default 5). The last settings argument is Hot Join (kept when left out). wait pauses a piped script.");
                break;
            case "wait": await Task.Delay(int.Parse(parts[1])); break;
            case "create": await Send(new CreateRoomMessage()); break;
            case "join": await Send(new JoinRoomMessage { Code = parts[1] }); break;
            case "leave": await Send(new LeaveRoomMessage()); break;
            case "team": await Send(new SetTeamMessage { Team = ParseTeam(parts[1]) }); break;
            case "settings":
                await Send(new SetSettingsMessage { Settings = new SettingsDto { TeamCount = int.Parse(parts[1]), GridSize = int.Parse(parts[2]), TimeLimitMinutes = parts.Length > 3 && parts[3] != "off" && parts[3] != "0" ? int.Parse(parts[3]) : null, GraceMinutes = parts.Length > 4 ? (parts[4] == "off" ? 0 : int.Parse(parts[4])) : null, Public = room?.Settings.Public ?? false, FogOfWar = room?.Settings.FogOfWar, HotJoin = parts.Length > 5 ? ParseHotJoin(parts[5]) : room?.Settings.HotJoin ?? HotJoin.Yes } });
                break;
            case "public":
            case "private":
                if (room == null) { Console.WriteLine("Not in a room."); break; }
                var current = room.Settings.Copy();
                current.Public = parts[0].ToLowerInvariant() == "public";
                await Send(new SetSettingsMessage { Settings = current });
                break;
            case "fog":
                if (room == null) { Console.WriteLine("Not in a room."); break; }
                var edited = room.Settings.Copy();
                edited.FogOfWar = parts[1].ToLowerInvariant() == "on";
                await Send(new SetSettingsMessage { Settings = edited });
                break;
            case "play": await Send(new SetPlayingMessage { Tile = parts[1] == "off" ? null : int.Parse(parts[1]) }); break;
            case "rooms": await Send(new ListRoomsMessage()); break;
            case "kick": await Send(new KickMessage { PlayerId = parts[1] }); break;
            case "start": await Send(new StartGameMessage()); break;
            case "lobby": await Send(new ReturnToLobbyMessage()); break;
            case "score":
                // "score 12 93.5%" scores that percent of the tile's maximum (needs the board and a known maximum)
                int tileIndex = int.Parse(parts[1]);
                int score;
                if (parts[2].EndsWith('%'))
                {
                    int? max = room?.Board != null && tileIndex >= 0 && tileIndex < room.Board.Tiles.Count ? room.Board.Tiles[tileIndex].MaxScore : null;
                    if (max == null) { Console.WriteLine("That tile's maximum isn't known; give a score instead."); break; }
                    score = (int)Math.Round(max.Value * double.Parse(parts[2].TrimEnd('%'), CultureInfo.InvariantCulture) / 100);
                }
                else score = int.Parse(parts[2]);
                await Send(new SubmitScoreMessage { Tile = tileIndex, Score = score });
                break;
            case "tiles":
                if (room?.Board == null) { Console.WriteLine("No board."); break; }
                for (int i = 0; i < room.Board.Tiles.Count; i++)
                {
                    var t = room.Board.Tiles[i];
                    Console.WriteLine($"{i,2} max {(t.MaxScore?.ToString() ?? "?"),8} {(t.Modifiers == null ? "-" : string.Join("+", t.Modifiers)),-18} {(t.Mods == null ? "" : string.Join("+", t.Mods) + " ")}{(t.Team is int tt ? $"T{tt + 1} {t.TopScore}" : "-")}");
                }
                break;
            case "state": Console.WriteLine(room == null ? "Not in a room." : Summary(room)); break;
            case "quit":
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Bye", CancellationToken.None);
                break;
            default: Console.WriteLine("Unknown command; type help."); break;
        }
    }
    catch (Exception e) when (e is IndexOutOfRangeException || e is FormatException)
    {
        Console.WriteLine("Missing or bad argument; type help.");
    }
}
await receiving;
return 0;

static int? ParseTeam(string text) => text.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : int.Parse(text) - 1;

static HotJoin ParseHotJoin(string text) => text.ToLowerInvariant() switch
{
    "yes" => HotJoin.Yes,
    "no" => HotJoin.No,
    "spectator" => HotJoin.Spectator,
    _ => throw new FormatException()
};

static string Describe(EventDto e) => e.Kind switch
{
    EventKind.TileUpdated => $"tile {e.Tile} {e.Claim} by {e.PlayerId} for team {e.Team + 1} ({e.Score})",
    EventKind.TeamChanged => $"{e.PlayerId} -> {(e.Team.HasValue ? $"team {e.Team + 1}" : "spectating")}",
    EventKind.GameEnded => e.Team.HasValue ? $"game over, team {e.Team + 1} wins" : "game over, draw",
    _ => $"{e.Kind} {e.PlayerId} {e.Name}".TrimEnd()
};

static string Summary(RoomSnapshot r)
{
    var sb = new StringBuilder($"room {r.Code} [{r.Phase}] host {r.HostId}, {r.Settings.TeamCount} teams, {r.Settings.GridSize}x{r.Settings.GridSize}");
    if (r.Settings.TimeLimitMinutes.HasValue) sb.Append($", {r.Settings.TimeLimitMinutes} min");
    sb.Append($", grace {r.Settings.GraceMinutes ?? 5} min, hot join {r.Settings.HotJoin}{(r.Settings.FogOfWar ?? true ? ", fog of war" : "")}");
    if (r.GraceEndsAt is DateTime graceEnds && r.Phase == BeatSaberBingo.Core.Rooms.RoomPhase.Running && graceEnds > DateTime.UtcNow) sb.Append($" (lines win in {(int)(graceEnds - DateTime.UtcNow).TotalSeconds}s)");
    sb.Append(" | ").Append(string.Join(", ", r.Players.Select(p => $"{p.Name}({p.Id}){(p.Team.HasValue ? $" T{p.Team + 1}" : "")}{(p.Connected ? "" : " [away]")}{(p.Playing is int now ? $" [playing {now}]" : "")}")));
    if (r.Board != null)
    {
        sb.AppendLine();
        for (int row = 0; row < r.Board.Size; row++)
            sb.Append("   ").AppendLine(string.Join(" ", Enumerable.Range(0, r.Board.Size).Select(c => r.Board.Tiles[row * r.Board.Size + c].Team is int t ? (t + 1).ToString() : ".")));
    }
    return sb.ToString().TrimEnd();
}
