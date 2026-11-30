using System;

namespace KitchenCoop {

    /// <summary>
    /// Host-side checks on what a client claims. Movement is predicted by the owning client (so it
    /// feels instant over Relay), which means the host must not trust where a chef says it is:
    /// a chef that covered more ground than its speed allows is flagged, and a flagged chef cannot
    /// interact with counters until it has moved legally for a while.
    /// </summary>
    public sealed class MovementGuard {

        private readonly float maxSpeed;
        private readonly float slack;
        private readonly float cooldown;

        private bool hasLast;
        private float lastX, lastZ, lastTime;
        private float flaggedUntil = float.NegativeInfinity;

        public int Violations { get; private set; }

        /// <param name="maxSpeed">Fastest legal speed, in metres per second.</param>
        /// <param name="slack">Extra distance tolerated per sample (network jitter, snapping).</param>
        /// <param name="cooldown">Seconds a flagged chef stays locked out of interactions.</param>
        public MovementGuard(float maxSpeed, float slack = 0.75f, float cooldown = 1.5f) {
            this.maxSpeed = maxSpeed;
            this.slack = slack;
            this.cooldown = cooldown;
        }

        /// <summary>Feeds the position the host sees at a given time. Returns false on a violation.</summary>
        public bool Sample(float x, float z, float time) {
            if (!hasLast) {
                Reset(x, z, time);
                return true;
            }
            float dt = Math.Max(time - lastTime, 0f);
            float dx = x - lastX, dz = z - lastZ;
            float distance = (float)Math.Sqrt(dx * dx + dz * dz);
            lastX = x; lastZ = z; lastTime = time;

            if (distance > maxSpeed * dt + slack) {
                Violations++;
                flaggedUntil = time + cooldown;
                return false;
            }
            return true;
        }

        /// <summary>Forgets history, for example after the host moves the chef itself (spawn, ownership change).</summary>
        public void Reset(float x, float z, float time) {
            hasLast = true;
            lastX = x; lastZ = z; lastTime = time;
        }

        public bool IsFlagged(float time) => time < flaggedUntil;
    }

    /// <summary>Token bucket: at most <c>burst</c> actions at once, refilled at <c>perSecond</c>.</summary>
    public sealed class RateLimiter {

        private readonly float perSecond;
        private readonly float burst;
        private float tokens;
        private float lastTime = float.NaN;

        public RateLimiter(float perSecond, float burst) {
            this.perSecond = perSecond;
            this.burst = burst;
            tokens = burst;
        }

        public bool TryTake(float time) {
            if (!float.IsNaN(lastTime)) tokens = Math.Min(burst, tokens + (time - lastTime) * perSecond);
            lastTime = time;
            if (tokens < 1f) return false;
            tokens -= 1f;
            return true;
        }
    }

    /// <summary>Result of a host-side interaction check, kept for the debug overlay and the tests.</summary>
    public enum InteractVerdict { Ok, NotPlaying, NoCounter, TooFar, TooFast, MovedIllegally }

    public static class InteractionRules {

        /// <summary>
        /// Furthest a chef can be from a counter's centre and still use it. The client selects a
        /// counter with a 2 m ray from its own centre; counters are about 1.5 m deep and the host sees
        /// the chef a little late, so the host allows some margin on top.
        /// </summary>
        public const float MaxReach = 3.2f;

        public static InteractVerdict Check(bool playing, bool hasCounter, float distance, bool rateOk, bool movementFlagged) {
            if (!playing) return InteractVerdict.NotPlaying;
            if (!hasCounter) return InteractVerdict.NoCounter;
            if (movementFlagged) return InteractVerdict.MovedIllegally;
            if (distance > MaxReach) return InteractVerdict.TooFar;
            if (!rateOk) return InteractVerdict.TooFast;
            return InteractVerdict.Ok;
        }
    }
}
