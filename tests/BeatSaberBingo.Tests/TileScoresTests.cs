using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class TileScoresTests
    {
        private static readonly RoomSnapshot Room = new RoomSnapshot { Players = { new PlayerDto { Id = "a", Name = "Alice", Team = 0 } } };

        private static string Text(TileDto tile) => string.Join(" ", TileScores.Rows(Room, tile).Select(r => $"{r.Name ?? "?"}/{r.Team}/{r.Score}{(r.Holder ? "*" : "")}"));

        [Fact]
        public void Best_first_with_the_holder_ahead_of_a_tie() =>
            Assert.Equal("Bob/1/500* Alice/0/500 Cara/0/300", Text(new TileDto
            {
                Team = 1, TopScore = 500, TopPlayerId = "b", TopPlayerName = "Bob",
                Scores = new List<PlayerScoreDto>
                {
                    new PlayerScoreDto { PlayerId = "c", Name = "Cara", Team = 0, Score = 300 },
                    new PlayerScoreDto { PlayerId = "a", Name = "Alice", Team = 0, Score = 500 },
                    new PlayerScoreDto { PlayerId = "b", Name = "Bob", Team = 1, Score = 500 }
                }
            }));

        [Fact]
        public void A_holder_hidden_by_the_fog_still_shows() =>
            Assert.Equal("Bob/1/500*", Text(new TileDto { Team = 1, TopScore = 500, TopPlayerId = "b", TopPlayerName = "Bob" }));

        [Fact]
        public void An_older_server_names_nobody_so_the_room_does() =>
            Assert.Equal("Bob/1/500* Alice/0/400 ?//300", Text(new TileDto
            {
                Team = 1, TopScore = 500, TopPlayerId = "b", TopPlayerName = "Bob",
                Scores = new List<PlayerScoreDto> { new PlayerScoreDto { PlayerId = "a", Score = 400 }, new PlayerScoreDto { PlayerId = "gone", Score = 300 } }
            }));

        [Fact]
        public void An_unclaimed_tile_has_no_rows() => Assert.Empty(TileScores.Rows(Room, new TileDto()));
    }
}
