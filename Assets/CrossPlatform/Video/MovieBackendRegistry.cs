using System;

namespace Maimai.CrossPlatform.Video
{
    public static class MovieBackendRegistry
    {
        public static Func<IMovieBackend> Create { get; set; } = () => new NullClockMovieBackend();
    }
}
