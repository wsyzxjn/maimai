using System;

namespace Maimai.CrossPlatform.Core
{
    // Configure on the main thread before the game's first Awake/AMDaemon poll.
    public sealed class CrossPlatformRuntimeConfig
    {
        public static CrossPlatformRuntimeConfig Current { get; } = new CrossPlatformRuntimeConfig();
        public bool FreePlay { get; set; } = true;
        public bool IsTarget => false;
        public bool UseCabinetSchedule => IsTarget || IsUseNetwork;
        public bool IsDummyTouchPanel { get; set; } = true;
        public bool IsDummyLed { get; set; } = true;
        public bool IsDummyQrCamera { get; set; } = true;
        public bool IsDummyPhotoCamera { get; set; } = true;
        public bool Is8Ch { get; set; }
        public bool IsIgnoreError { get; set; } = true;
        public bool EnableLanPartySockets => false;
        public Uri GameServerUri { get; set; }
        public string GameServerHost { get; set; } = "";
        public bool IsUseNetwork => GameServerUri != null && GameServerUri.IsAbsoluteUri &&
            (GameServerUri.Scheme == Uri.UriSchemeHttp || GameServerUri.Scheme == Uri.UriSchemeHttps);
        public string BoardId { get; set; } = "A63E-01A00000000";
        public string KeychipId { get; set; } = "A63E-01A00000000";
        public uint LocationId { get; set; } = 1;
        public bool VirtualAimeEnabled { get; set; }
        public Func<bool> AimeBackendAvailable { get; set; }
    }
}
