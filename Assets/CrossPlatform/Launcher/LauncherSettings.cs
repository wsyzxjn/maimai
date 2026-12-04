using System;
using System.Text;
using Maimai.CrossPlatform.Controls;
using Maimai.CrossPlatform.Core;
using UnityEngine;

namespace Maimai.CrossPlatform.Launcher
{
    internal enum SourceMode
    {
        LocalDirectory,
        RemoteHttp
    }

    [Serializable]
    internal sealed class LauncherSettings
    {
#if UNITY_STANDALONE || UNITY_EDITOR
        internal static bool SupportsLocal => true;
        public SourceMode Mode = SourceMode.LocalDirectory;
#else
        internal static bool SupportsLocal => false;
        public SourceMode Mode = SourceMode.RemoteHttp;
#endif
        public string DataRoot = "", OptionRoot = "", ContentServerUrl = "", ApiToken = "", Nickname = "LOCAL";
        public bool OnlineServerEnabled;
        public string TitleServerUrl = "", AimeAccessCode = "", PlayerUuid = "", TitleAesKey = "", TitleAesIv = "", TitleSalt = "";
        public CabinetViewport.Layout Viewport;
        public int AudioOffsetMs;
        public int TouchRadius = 32;
        public TouchOverlayMode TouchOverlay = TouchOverlayMode.Active;
        public bool AutoAime = true, CornerEntry;
        internal static LauncherSettings Active { get; set; } = new LauncherSettings();
        internal LauncherSettings Copy() => (LauncherSettings)MemberwiseClone();
        private const string Key = "launcher-settings";
        private static IStorage Store()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            var storage = new WebGlStorageBridge();
#else
            var storage = new FileSystemStorage(Application.persistentDataPath);
#endif
            storage.Initialize();
            return storage;
        }
        internal static LauncherSettings Load(out bool saved)
        {
            var settings = new LauncherSettings();
            saved = false;
            try
            {
                if (Store().TryRead(Key, out var bytes))
                {
                    JsonUtility.FromJsonOverwrite(Encoding.UTF8.GetString(bytes), settings);
                    saved = true;
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("Launcher settings: " + e.Message);
            }
            settings.AudioOffsetMs = Mathf.Clamp(settings.AudioOffsetMs, -100, 100);
            settings.TouchRadius = settings.TouchRadius <= 0 ? 32 : Mathf.Clamp(settings.TouchRadius, 16, 56);
            if (!Enum.IsDefined(typeof(CabinetViewport.Layout), settings.Viewport))
                settings.Viewport = CabinetViewport.Layout.Full;
            if (!Enum.IsDefined(typeof(TouchOverlayMode), settings.TouchOverlay))
                settings.TouchOverlay = TouchOverlayMode.Active;
            if (!saved && Input.touchSupported)
                settings.CornerEntry = true;
            if (!SupportsLocal)
                settings.Mode = SourceMode.RemoteHttp;
            if (string.IsNullOrWhiteSpace(settings.Nickname))
                settings.Nickname = "LOCAL";
            return settings;
        }
        internal void Save() => Store().Write(Key, Encoding.UTF8.GetBytes(JsonUtility.ToJson(this, true)));
    }
}
