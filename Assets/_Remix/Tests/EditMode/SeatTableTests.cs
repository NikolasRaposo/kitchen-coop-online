using KitchenCoop;
using NUnit.Framework;

namespace KitchenCoop.Tests {

    public class SeatTableTests {

        private static SeatTable NewTable() => new SeatTable(colorCount: 8);

        private static int Join(SeatTable table, string playerId, ulong clientId, RoomPhase phase = RoomPhase.Room) {
            Approval approval = table.Approve(playerId, phase);
            Assert.IsTrue(approval.Approved, approval.Reason);
            return table.Connect(approval, playerId, playerId, clientId);
        }

        [Test]
        public void FourPeopleFitAndTheFifthIsRefusedWithAReason() {
            SeatTable table = NewTable();
            for (int i = 0; i < 4; i++) Join(table, "p" + i, (ulong)i);

            Approval fifth = table.Approve("p4", RoomPhase.Room);

            Assert.IsFalse(fifth.Approved);
            StringAssert.Contains("full", fifth.Reason);
        }

        [Test]
        public void APersonTakesTheSeatOfABotWhenTheRoomIsFull() {
            SeatTable table = NewTable();
            Join(table, "host", 0);
            table.AddBot("Bot A");
            table.AddBot("Bot B");
            table.AddBot("Bot C");
            Assert.AreEqual(4, table.Count);

            Join(table, "guest", 1);

            Assert.AreEqual(4, table.Count);
            Assert.AreEqual(2, table.BotCount);
            Assert.AreEqual(2, table.HumanCount);
        }

        [Test]
        public void NobodyNewJoinsDuringTheMatch() {
            SeatTable table = NewTable();
            Join(table, "host", 0);

            Approval late = table.Approve("stranger", RoomPhase.Match);

            Assert.IsFalse(late.Approved);
            StringAssert.Contains("already cooking", late.Reason);
        }

        [Test]
        public void DroppingMidMatchKeepsTheSeatAndHandsItToTheBot() {
            SeatTable table = NewTable();
            Join(table, "host", 0);
            int seat = Join(table, "guest", 7);

            table.Disconnect(7, RoomPhase.Match);

            Assert.AreEqual(2, table.Count);
            Assert.IsFalse(table[seat].IsConnected);
            Assert.IsTrue(table[seat].IsBotControlled);
            Assert.AreEqual(Seat.NoClient, table[seat].ClientId);
        }

        [Test]
        public void ReconnectingWithTheSamePlayerIdGetsTheSameSeatBack() {
            SeatTable table = NewTable();
            Join(table, "host", 0);
            int seat = Join(table, "guest", 7);
            int color = table[seat].ColorId;
            table.Disconnect(7, RoomPhase.Match);

            Approval back = table.Approve("guest", RoomPhase.Match);
            int again = table.Connect(back, "guest", "guest", 12);

            Assert.IsTrue(back.Approved);
            Assert.AreEqual(seat, again);
            Assert.AreEqual(12UL, table[seat].ClientId);
            Assert.AreEqual(color, table[seat].ColorId);
            Assert.IsFalse(table[seat].IsBotControlled);
        }

        [Test]
        public void ASecondConnectionOfTheSamePlayerReplacesTheStaleOne() {
            SeatTable table = NewTable();
            Join(table, "host", 0);
            int seat = Join(table, "guest", 7);

            // Reload before the host noticed the old connection was gone.
            Approval approval = table.Approve("guest", RoomPhase.Match);
            table.Connect(approval, "guest", "guest", 9);

            Assert.AreEqual(7UL, approval.ReplacesClientId);
            Assert.AreEqual(9UL, table[seat].ClientId);
            // The old connection's disconnect no longer touches the seat.
            Assert.AreEqual(-1, table.Disconnect(7, RoomPhase.Match));
            Assert.IsTrue(table[seat].IsConnected);
        }

        [Test]
        public void LeavingTheRoomBeforeTheMatchFreesTheSeat() {
            SeatTable table = NewTable();
            Join(table, "host", 0);
            Join(table, "guest", 3);

            table.Disconnect(3, RoomPhase.Room);

            Assert.AreEqual(1, table.Count);
            Assert.AreEqual(-1, table.IndexOfPlayer("guest"));
        }

        [Test]
        public void ColorsAreUniqueAndBotsAreAlwaysReady() {
            SeatTable table = NewTable();
            int host = Join(table, "host", 0);
            int bot = table.AddBot("Bot");

            Assert.AreNotEqual(table[host].ColorId, table[bot].ColorId);
            Assert.IsFalse(table.TrySetColor(host, table[bot].ColorId));
            Assert.IsTrue(table[bot].IsReady);
            Assert.IsFalse(table.AllHumansReady);

            table.SetReady(host, true);
            Assert.IsTrue(table.AllHumansReady);
        }

        [Test]
        public void AnEmptyPlayerIdIsRefused() {
            Assert.IsFalse(NewTable().Approve("", RoomPhase.Room).Approved);
        }
    }

    public class InteractionGuardTests {

        [Test]
        public void WalkingAtFullSpeedIsFine() {
            var guard = new MovementGuard(maxSpeed: 7f, slack: 0.5f);
            float x = 0f;
            for (int frame = 0; frame <= 60; frame++) {
                Assert.IsTrue(guard.Sample(x, 0f, frame / 60f));
                x += 7f / 60f;
            }
            Assert.AreEqual(0, guard.Violations);
            Assert.IsFalse(guard.IsFlagged(1f));
        }

        [Test]
        public void ATeleportIsFlaggedForTheCooldown() {
            var guard = new MovementGuard(maxSpeed: 7f, slack: 0.5f, cooldown: 1.5f);
            guard.Sample(0f, 0f, 0f);

            bool ok = guard.Sample(6f, 0f, 1f / 60f);

            Assert.IsFalse(ok);
            Assert.AreEqual(1, guard.Violations);
            Assert.IsTrue(guard.IsFlagged(1f));
            Assert.IsFalse(guard.IsFlagged(2f));
        }

        [Test]
        public void ResetForgetsAHostSideMove() {
            var guard = new MovementGuard(maxSpeed: 7f, slack: 0.5f);
            guard.Sample(0f, 0f, 0f);
            guard.Reset(10f, 10f, 0.01f);

            Assert.IsTrue(guard.Sample(10.05f, 10f, 0.02f));
        }

        [Test]
        public void TheRateLimiterAllowsABurstThenRefills() {
            var limiter = new RateLimiter(perSecond: 10f, burst: 3f);
            Assert.IsTrue(limiter.TryTake(0f));
            Assert.IsTrue(limiter.TryTake(0f));
            Assert.IsTrue(limiter.TryTake(0f));
            Assert.IsFalse(limiter.TryTake(0f));
            Assert.IsTrue(limiter.TryTake(0.1f));
        }

        [Test]
        public void TheVerdictNamesTheFirstBrokenRule() {
            Assert.AreEqual(InteractVerdict.NotPlaying, InteractionRules.Check(false, true, 1f, true, false));
            Assert.AreEqual(InteractVerdict.NoCounter, InteractionRules.Check(true, false, 1f, true, false));
            Assert.AreEqual(InteractVerdict.MovedIllegally, InteractionRules.Check(true, true, 1f, true, true));
            Assert.AreEqual(InteractVerdict.TooFar, InteractionRules.Check(true, true, InteractionRules.MaxReach + 0.1f, true, false));
            Assert.AreEqual(InteractVerdict.TooFast, InteractionRules.Check(true, true, 1f, false, false));
            Assert.AreEqual(InteractVerdict.Ok, InteractionRules.Check(true, true, 1f, true, false));
        }
    }
}
