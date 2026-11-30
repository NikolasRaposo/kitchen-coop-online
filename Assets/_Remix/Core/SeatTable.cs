using System;
using System.Collections.Generic;

namespace KitchenCoop {

    /// <summary>Where the room is: picking chefs (people may come and go) or cooking (seats are fixed).</summary>
    public enum RoomPhase { Room, Match }

    /// <summary>One chef slot. A seat is played by a person, or by a bot when nobody is there.</summary>
    public sealed class Seat {
        public const ulong NoClient = ulong.MaxValue;

        public string PlayerId = "";
        public string Name = "";
        public int ColorId;
        /// <summary>A seat that was created as a bot (no person ever owned it).</summary>
        public bool IsBot;
        /// <summary>The person who owns the seat is connected right now.</summary>
        public bool IsConnected;
        public ulong ClientId = NoClient;
        public bool IsReady;

        /// <summary>The host's AI drives this chef: a bot seat, or a person who dropped mid-match.</summary>
        public bool IsBotControlled => IsBot || !IsConnected;

        public Seat Clone() => (Seat)MemberwiseClone();
    }

    public readonly struct Approval {
        public readonly bool Approved;
        public readonly string Reason;
        /// <summary>Seat index the connection will take (or -1 for a new seat).</summary>
        public readonly int SeatIndex;
        /// <summary>A stale connection of the same player that the host should drop.</summary>
        public readonly ulong ReplacesClientId;

        private Approval(bool approved, string reason, int seatIndex, ulong replaces) {
            Approved = approved;
            Reason = reason;
            SeatIndex = seatIndex;
            ReplacesClientId = replaces;
        }

        public static Approval Yes(int seatIndex, ulong replaces = Seat.NoClient) => new Approval(true, null, seatIndex, replaces);
        public static Approval No(string reason) => new Approval(false, reason, -1, Seat.NoClient);
    }

    /// <summary>
    /// The host's list of seats, keyed by Authentication player id rather than by connection, so
    /// a reload (new connection, same player id) gets the same chef back. Pure C#, no Netcode:
    /// RoomState mirrors it into a NetworkList.
    /// </summary>
    public sealed class SeatTable {

        public const int MaxSeats = 4;

        private readonly List<Seat> seats = new List<Seat>();
        private readonly int colorCount;

        public SeatTable(int colorCount) {
            this.colorCount = Math.Max(colorCount, MaxSeats);
        }

        public IReadOnlyList<Seat> Seats => seats;
        public int Count => seats.Count;
        public Seat this[int index] => seats[index];

        public int HumanCount {
            get {
                int n = 0;
                foreach (Seat s in seats) if (!s.IsBot) n++;
                return n;
            }
        }

        public int IndexOfPlayer(string playerId) {
            if (string.IsNullOrEmpty(playerId)) return -1;
            for (int i = 0; i < seats.Count; i++) if (!seats[i].IsBot && seats[i].PlayerId == playerId) return i;
            return -1;
        }

        public int IndexOfClient(ulong clientId) {
            for (int i = 0; i < seats.Count; i++) if (!seats[i].IsBot && seats[i].IsConnected && seats[i].ClientId == clientId) return i;
            return -1;
        }

        /// <summary>Decides whether a connecting player gets in, and which seat they get.</summary>
        public Approval Approve(string playerId, RoomPhase phase) {
            if (string.IsNullOrEmpty(playerId)) return Approval.No("Sign-in failed. Reload the page and try again.");

            int existing = IndexOfPlayer(playerId);
            if (existing >= 0) {
                // Same player again: a reload, or a second tab of the same browser profile.
                Seat seat = seats[existing];
                return Approval.Yes(existing, seat.IsConnected ? seat.ClientId : Seat.NoClient);
            }

            if (phase == RoomPhase.Match) return Approval.No("This kitchen is already cooking. Ask for a new room code.");
            if (HumanCount >= MaxSeats) return Approval.No("This room is full (4 chefs).");
            return Approval.Yes(-1);
        }

        /// <summary>Puts an approved connection in its seat. Returns the seat index.</summary>
        public int Connect(Approval approval, string playerId, string name, ulong clientId) {
            if (!approval.Approved) throw new InvalidOperationException("Connection was not approved.");

            int index = approval.SeatIndex;
            if (index < 0) {
                if (seats.Count >= MaxSeats) {
                    // A person takes the place of a bot.
                    int bot = LastBotIndex();
                    if (bot < 0) throw new InvalidOperationException("No free seat.");
                    seats.RemoveAt(bot);
                }
                seats.Add(new Seat { PlayerId = playerId, ColorId = FirstFreeColor() });
                index = seats.Count - 1;
            }

            Seat seat = seats[index];
            seat.Name = string.IsNullOrEmpty(name) ? seat.Name : name;
            seat.IsConnected = true;
            seat.ClientId = clientId;
            seat.IsReady = false;
            return index;
        }

        /// <summary>
        /// A connection went away. In the room the seat is freed; during the match it is kept for
        /// the player, and the host's bot drives the chef until they come back.
        /// Returns the seat index that changed, or -1.
        /// </summary>
        public int Disconnect(ulong clientId, RoomPhase phase) {
            int index = IndexOfClient(clientId);
            if (index < 0) return -1;
            if (phase == RoomPhase.Room) {
                seats.RemoveAt(index);
            } else {
                seats[index].IsConnected = false;
                seats[index].ClientId = Seat.NoClient;
            }
            return index;
        }

        /// <summary>Adds a bot chef if there is room. Returns its index, or -1.</summary>
        public int AddBot(string name) {
            if (seats.Count >= MaxSeats) return -1;
            seats.Add(new Seat { IsBot = true, Name = name, ColorId = FirstFreeColor(), IsReady = true });
            return seats.Count - 1;
        }

        public bool RemoveBot(int index) {
            if (index < 0 || index >= seats.Count || !seats[index].IsBot) return false;
            seats.RemoveAt(index);
            return true;
        }

        public int BotCount {
            get {
                int n = 0;
                foreach (Seat s in seats) if (s.IsBot) n++;
                return n;
            }
        }

        public bool TrySetColor(int seatIndex, int colorId) {
            if (seatIndex < 0 || seatIndex >= seats.Count || colorId < 0 || colorId >= colorCount) return false;
            for (int i = 0; i < seats.Count; i++) if (i != seatIndex && seats[i].ColorId == colorId) return false;
            seats[seatIndex].ColorId = colorId;
            return true;
        }

        public void SetReady(int seatIndex, bool ready) {
            if (seatIndex >= 0 && seatIndex < seats.Count) seats[seatIndex].IsReady = ready;
        }

        /// <summary>Every connected person is ready (bots always are).</summary>
        public bool AllHumansReady {
            get {
                bool anyHuman = false;
                foreach (Seat s in seats) {
                    if (s.IsBot || !s.IsConnected) continue;
                    anyHuman = true;
                    if (!s.IsReady) return false;
                }
                return anyHuman;
            }
        }

        private int LastBotIndex() {
            for (int i = seats.Count - 1; i >= 0; i--) if (seats[i].IsBot) return i;
            return -1;
        }

        private int FirstFreeColor() {
            for (int c = 0; c < colorCount; c++) {
                bool used = false;
                foreach (Seat s in seats) if (s.ColorId == c) { used = true; break; }
                if (!used) return c;
            }
            return 0;
        }
    }
}
