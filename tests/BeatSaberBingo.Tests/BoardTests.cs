using System;
using System.Linq;
using BeatSaberBingo.Core.Rules;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class BoardTests
    {
        private static Board NewBoard(int size = 5) => new Board(size, TestData.Tiles(size * size));

        [Fact]
        public void Any_score_claims_an_empty_tile()
        {
            var board = NewBoard();
            var outcome = board.Apply(3, team: 0, "a", 100);

            Assert.Equal(ClaimKind.Claimed, outcome.Kind);
            Assert.Null(outcome.PreviousTeam);
            Assert.Equal(0, board.Tiles[3].HoldingTeam);
            Assert.Equal(100, board.Tiles[3].TopScore);
            Assert.Equal("a", board.Tiles[3].TopPlayerId);
        }

        [Fact]
        public void A_teammate_raises_the_top_score_with_a_higher_one()
        {
            var board = NewBoard();
            board.Apply(0, 0, "a", 100);
            var outcome = board.Apply(0, 0, "c", 150);

            Assert.Equal(ClaimKind.Raised, outcome.Kind);
            Assert.Equal(0, board.Tiles[0].HoldingTeam);
            Assert.Equal(150, board.Tiles[0].TopScore);
            Assert.Equal("c", board.Tiles[0].TopPlayerId);
        }

        [Theory]
        [InlineData(100)]
        [InlineData(50)]
        public void A_teammate_score_that_is_not_higher_changes_nothing(int score)
        {
            var board = NewBoard();
            board.Apply(0, 0, "a", 100);
            var outcome = board.Apply(0, 0, "c", score);

            Assert.Equal(ClaimKind.None, outcome.Kind);
            Assert.Equal(100, board.Tiles[0].TopScore);
            Assert.Equal("a", board.Tiles[0].TopPlayerId);
        }

        [Fact]
        public void Another_team_steals_with_a_strictly_higher_score()
        {
            var board = NewBoard();
            board.Apply(0, 0, "a", 100);
            var outcome = board.Apply(0, 1, "b", 101);

            Assert.Equal(ClaimKind.Stolen, outcome.Kind);
            Assert.Equal(0, outcome.PreviousTeam);
            Assert.Equal(1, board.Tiles[0].HoldingTeam);
            Assert.Equal(101, board.Tiles[0].TopScore);
        }

        [Theory]
        [InlineData(100)]
        [InlineData(99)]
        public void Ties_and_lower_scores_keep_the_holder(int score)
        {
            var board = NewBoard();
            board.Apply(0, 0, "a", 100);
            var outcome = board.Apply(0, 1, "b", score);

            Assert.Equal(ClaimKind.None, outcome.Kind);
            Assert.Equal(0, board.Tiles[0].HoldingTeam);
            Assert.Equal("a", board.Tiles[0].TopPlayerId);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(5)]
        [InlineData(7)]
        public void A_board_has_every_row_column_and_both_diagonals(int size)
        {
            var board = NewBoard(size);

            Assert.Equal(2 * size + 2, board.Lines.Count);
            Assert.All(board.Lines, line => Assert.Equal(size, line.Tiles.Distinct().Count()));
            Assert.Equal(new[] { 0, size + 1, 2 * (size + 1) }, board.Lines.Single(l => l.Kind == LineKind.Diagonal && l.Index == 0).Tiles.Take(3));
            Assert.Equal(new[] { size - 1, 2 * size - 2 }, board.Lines.Single(l => l.Kind == LineKind.Diagonal && l.Index == 1).Tiles.Take(2));
        }

        [Fact]
        public void A_full_row_column_or_diagonal_is_found()
        {
            var row = NewBoard();
            foreach (int i in new[] { 10, 11, 12, 13, 14 }) row.Apply(i, 1, "b", 1);
            Assert.Equal((LineKind.Row, 2), (row.FindLine(1).Kind, row.FindLine(1).Index));

            var column = NewBoard();
            foreach (int i in new[] { 4, 9, 14, 19, 24 }) column.Apply(i, 0, "a", 1);
            Assert.Equal((LineKind.Column, 4), (column.FindLine(0).Kind, column.FindLine(0).Index));

            var diagonal = NewBoard();
            foreach (int i in new[] { 4, 8, 12, 16, 20 }) diagonal.Apply(i, 0, "a", 1);
            Assert.Equal((LineKind.Diagonal, 1), (diagonal.FindLine(0).Kind, diagonal.FindLine(0).Index));
        }

        [Fact]
        public void A_line_with_a_tile_held_by_another_team_does_not_count()
        {
            var board = NewBoard();
            foreach (int i in new[] { 0, 1, 2, 3 }) board.Apply(i, 0, "a", 1);
            board.Apply(4, 1, "b", 1);

            Assert.Null(board.FindLine(0));
            Assert.Null(board.FindLine(1));
            Assert.Equal(4, board.CountTiles(0));
            Assert.Equal(1, board.CountTiles(1));
        }

        [Fact]
        public void A_board_needs_exactly_size_squared_tiles()
        {
            Assert.Throws<ArgumentException>(() => new Board(5, TestData.Tiles(24)));
        }

        [Fact]
        public void Each_player_keeps_their_best_score_even_when_it_takes_nothing()
        {
            var board = NewBoard();
            board.Apply(0, 0, "a", 500);
            board.Apply(0, 1, "b", 300);   // too low to steal, still b's best
            board.Apply(0, 1, "b", 200);   // lower: b's best stays
            board.Apply(0, 0, "a", 400);   // lower: a's best stays

            Assert.Equal(500, board.Tiles[0].BestScores["a"].Score);
            Assert.Equal(300, board.Tiles[0].BestScores["b"].Score);
            Assert.Empty(board.Tiles[1].BestScores);
        }
    }
}
