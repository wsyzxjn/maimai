namespace Maimai.CrossPlatform.Audio
{
    // Both virtual transports preserve fractional milliseconds across pause/resume.
    internal struct PlaybackClock
    {
        private double originMs;
        private double offsetMs;
        internal bool Running { get; private set; }

        internal double Position(double nowSeconds) => Running
            ? offsetMs + (nowSeconds * 1000d - originMs) : offsetMs;

        internal void Set(double nowSeconds, double positionMs, bool running)
        {
            originMs = nowSeconds * 1000d;
            offsetMs = positionMs;
            Running = running;
        }
    }
}
