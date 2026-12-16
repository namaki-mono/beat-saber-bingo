using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class SettingsRequestsTests
    {
        private static readonly SettingsDto Server = SettingsDto.From(RoomSettings.Default);

        private static SettingsDto With(SettingsDto from, int grace, int? teams = null)
        {
            var next = from.Copy();
            next.GraceMinutes = grace;
            if (teams.HasValue) next.TeamCount = teams.Value;
            return next;
        }

        [Fact]
        public void A_change_shows_at_once_and_is_sent_once()
        {
            var requests = new SettingsRequests();
            var next = With(Server, 3);
            requests.Change(next);

            Assert.Same(next, requests.Shown(Server));
            Assert.Same(next, requests.TakeUnsent());
            Assert.Null(requests.TakeUnsent());
            Assert.Same(next, requests.Shown(Server));   // still on its way
        }

        [Fact]
        public void A_burst_of_changes_sends_only_the_last()
        {
            var requests = new SettingsRequests();
            for (int grace = 2; grace <= 6; grace++) requests.Change(With(requests.Shown(Server), grace));

            Assert.Equal(6, requests.TakeUnsent().GraceMinutes);
            Assert.Null(requests.TakeUnsent());
        }

        [Fact]
        public void Quick_changes_to_two_settings_both_reach_the_server()
        {
            var requests = new SettingsRequests();
            requests.Change(With(requests.Shown(Server), 4));
            var second = requests.Shown(Server).Copy();
            second.TeamCount = 4;
            requests.Change(second);

            var sent = requests.TakeUnsent();
            Assert.Equal(4, sent.GraceMinutes);
            Assert.Equal(4, sent.TeamCount);
        }

        [Fact]
        public void An_answer_while_a_newer_change_waits_keeps_showing_the_host_choice()
        {
            var requests = new SettingsRequests();
            requests.Change(With(Server, 2));
            requests.TakeUnsent();
            var newer = With(Server, 5);
            requests.Change(newer);

            requests.Answered();   // the answer to 2: must not show 2 or the server's old value

            Assert.Same(newer, requests.Shown(Server));
        }

        [Fact]
        public void An_answer_while_two_sends_are_on_their_way_waits_for_the_second()
        {
            var requests = new SettingsRequests();
            requests.Change(With(Server, 2));
            requests.TakeUnsent();
            var newer = With(Server, 5);
            requests.Change(newer);
            requests.TakeUnsent();

            requests.Answered();
            Assert.Same(newer, requests.Shown(Server));
            requests.Answered();
            Assert.Same(Server, requests.Shown(Server));
        }

        [Fact]
        public void The_last_answer_shows_the_server_again_so_a_refused_change_snaps_back()
        {
            var requests = new SettingsRequests();
            requests.Change(With(Server, 99));
            requests.TakeUnsent();

            requests.Answered();   // an error, or a snapshot without the change

            Assert.Null(requests.Wanted);
            Assert.Same(Server, requests.Shown(Server));
        }

        [Fact]
        public void An_answer_before_the_change_is_sent_keeps_it()
        {
            var requests = new SettingsRequests();
            var next = With(Server, 3);
            requests.Change(next);

            requests.Answered();   // someone joined during the pause

            Assert.Same(next, requests.Shown(Server));
            Assert.Same(next, requests.TakeUnsent());
        }

        [Fact]
        public void Reset_forgets_everything()
        {
            var requests = new SettingsRequests();
            requests.Change(With(Server, 3));
            requests.TakeUnsent();
            requests.Change(With(Server, 4));

            requests.Reset();

            Assert.Null(requests.Wanted);
            Assert.Null(requests.TakeUnsent());
            requests.Answered();
            Assert.Same(Server, requests.Shown(Server));
        }
    }
}
