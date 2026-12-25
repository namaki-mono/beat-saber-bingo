using System.Collections.Generic;
using System.Linq;

namespace BeatSaberBingo.Core.Protocol
{
    /// <summary>One line of a tile's score list.</summary>
    public sealed class TileScoreRow
    {
        public string PlayerId;
        /// <summary>Null when nobody in the room knows the player's name anymore.</summary>
        public string Name;
        public int? Team;
        public int Score;
        /// <summary>Whether this score holds the tile.</summary>
        public bool Holder;
    }

    public static class TileScores
    {
        /// <summary>
        /// The scores on a tile, best first, as far as the snapshot carries them. The holder leads, also among equal scores,
        /// and is there even when the fog of war left their team's scores out.
        /// </summary>
        public static List<TileScoreRow> Rows(RoomSnapshot room, TileDto tile)
        {
            var rows = (tile.Scores ?? new List<PlayerScoreDto>()).Where(s => !tile.Team.HasValue || s.PlayerId != tile.TopPlayerId).Select(s =>
            {
                // An older server sends only the id and score
                var player = room.Players.FirstOrDefault(p => p.Id == s.PlayerId);
                return new TileScoreRow { PlayerId = s.PlayerId, Name = s.Name ?? player?.Name, Team = s.Team ?? player?.Team, Score = s.Score };
            }).OrderByDescending(r => r.Score).ToList();

            if (tile.Team.HasValue)
                rows.Insert(0, new TileScoreRow
                {
                    PlayerId = tile.TopPlayerId,
                    Name = tile.TopPlayerName ?? room.Players.FirstOrDefault(p => p.Id == tile.TopPlayerId)?.Name,
                    Team = tile.Team,
                    Score = tile.TopScore,
                    Holder = true
                });
            return rows;
        }
    }
}
