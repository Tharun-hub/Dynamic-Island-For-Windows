using System;

namespace WinIsland
{
    // Pure timeline math, shared by rendering and seeking. All positions are
    // absolute Windows media ticks; only the displayed labels are relative.
    internal readonly struct MediaTimeline
    {
        public readonly long Start, End, Position, SeekMin, SeekMax;
        public readonly DateTimeOffset Updated;
        public long Duration => Math.Max(0, End - Start);

        public MediaTimeline(long start, long end, long position, long min, long max, DateTimeOffset updated)
        {
            Start = start;
            End = Math.Max(start, end);
            Position = Math.Clamp(position, Start, End);
            Updated = updated;
            // Some desktop players leave both seek bounds at zero despite
            // advertising position control. Use the full track in that case.
            bool boundsProvided = min != 0 || max != 0;
            SeekMin = boundsProvided ? Math.Clamp(min, Start, End) : Start;
            SeekMax = boundsProvided ? Math.Clamp(max, SeekMin, End) : End;
        }

        public bool CanSeek => Duration > 0 && SeekMax > SeekMin;

        public long SeekTarget(double fraction) => Math.Clamp(
            Start + (long)(Math.Clamp(fraction, 0, 1) * Duration), SeekMin, SeekMax);

        public double Fraction(long position) => Duration > 0
            ? Math.Clamp((double)(position - Start) / Duration, 0, 1) : 0;

        public long PositionAt(DateTimeOffset now, bool playing, double rate)
        {
            double elapsed = (now - Updated).TotalSeconds;
            if (!playing || elapsed <= 0 || elapsed >= 3600 || !double.IsFinite(rate)) return Position;
            double ticks = Position + elapsed * rate * TimeSpan.TicksPerSecond;
            return (long)Math.Clamp(ticks, Start, End);
        }
    }
}
