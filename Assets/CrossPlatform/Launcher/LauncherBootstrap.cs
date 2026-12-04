using System;
using System.Collections;
using Main;
using Maimai.CrossPlatform.Content;
using Maimai.CrossPlatform.Controls;
using Maimai.CrossPlatform.Core;
using Maimai.CrossPlatform.Net;
using UnityEngine;

namespace Maimai.CrossPlatform.Launcher
{
    internal sealed class LauncherBootstrap : MonoBehaviour
    {
        private GameObject game;
        private LauncherUI ui;
        private bool playing, loading, oldCursor;
        internal static bool PanelOpen { get; private set; }
        internal LauncherSettings Settings { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Gate()
        {
            var main = FindAnyObjectByType<GameMainObject>(FindObjectsInactive.Include);
            if (!main)
            {
                ContentBootstrap.Install(!LauncherSettings.SupportsLocal, ContentProviderConfig.FromEnvironment());
                return;
            }
            main.gameObject.SetActive(false);
            var host = new GameObject("Sinmai Launcher").AddComponent<LauncherBootstrap>();
            host.game = main.gameObject;
        }
        private void Start()
        {
            Settings = LauncherSettings.Load(out var saved);
            string[] args = Environment.GetCommandLineArgs();
            bool force = Array.IndexOf(args, "--launcher") >= 0;
            bool remote = Array.IndexOf(args, "--remote-content") >= 0;
            bool autoStart = Array.IndexOf(args, "--auto-start") >= 0;
            string server = ContentProviderConfig.ServerOverride();
            Settings.ApiToken = ContentProviderConfig.TokenOverride() ?? (server == null || server == Settings.ContentServerUrl ? Settings.ApiToken : "");
            Settings.ContentServerUrl =
                server ?? (string.IsNullOrWhiteSpace(Settings.ContentServerUrl) ? ContentProviderConfig.DefaultUrl
                                                                                : Settings.ContentServerUrl);
            bool bypass = remote || MediaTrace.LogStages || (!LauncherSettings.SupportsLocal && server != null);
#if UNITY_STANDALONE || UNITY_EDITOR
            string root = CrossPlatformPaths.LaunchArgument("data-root", "MAIMAI_DATA_ROOT");
            string opt = CrossPlatformPaths.LaunchArgument("option-root", "MAIMAI_OPTION_ROOT");
            if (root.Length > 0)
            {
                Settings.DataRoot = root;
                Settings.Mode = SourceMode.LocalDirectory;
                bypass = true;
            }
            if (opt.Length > 0)
                Settings.OptionRoot = opt;
            if (MediaTrace.LogStages && string.IsNullOrEmpty(Settings.DataRoot))
                Settings.DataRoot = CrossPlatformPaths.DataRoot;
#endif
            if (remote)
                Settings.Mode = SourceMode.RemoteHttp;
            string titleServer = CrossPlatformPaths.LaunchArgument("title-server", "MAIMAI_TITLE_SERVER_URL");
            if (titleServer.Length > 0)
            {
                Settings.OnlineServerEnabled = true;
                Settings.TitleServerUrl = titleServer;
            }
            string aimeCode = CrossPlatformPaths.LaunchArgument("aime-code", "MAIMAI_AIME_ACCESS_CODE");
            if (aimeCode.Length > 0)
                Settings.AimeAccessCode = aimeCode;
            string playerUuid = CrossPlatformPaths.LaunchArgument("player-uuid", "MAIMAI_PLAYER_UUID");
            if (playerUuid.Length > 0)
                Settings.PlayerUuid = playerUuid;
            if (autoStart)
            {
                bypass = true;
                Settings.CornerEntry = true;
            }
            ui = gameObject.AddComponent<LauncherUI>();
            if (MediaTrace.LogStages)
                UnityEngine.Debug.Log($"Launcher saved={saved} explicit={bypass} forced={force}");
            if (!force && (saved || bypass))
                AutoStart();
            else
                Open(false);
        }
        private async void AutoStart()
        {
            try
            {
                await LauncherSource.Inspect(Settings);
                Begin(Settings);
            }
            catch (Exception e)
            {
                Open(false, e.Message);
            }
        }
        private void Begin(LauncherSettings chosen)
        {
            var config = new ContentProviderConfig(chosen.Mode == SourceMode.RemoteHttp
                                                       ? chosen.ContentServerUrl
                                                       : ContentProviderConfig.ServerOverride() ??
                                                             ContentProviderConfig.DefaultUrl,
                                                   ContentProviderConfig.CacheRoot, chosen.ApiToken);
            loading = true;
            Settings = chosen;
            LauncherSettings.Active = chosen.Copy();
            CrossPlatformPaths.SelectedDataRoot = chosen.Mode == SourceMode.LocalDirectory ? chosen.DataRoot : null;
            CrossPlatformPaths.SelectedOptionRoot = chosen.OptionRoot;
            CabinetViewport.Select(chosen.Viewport);
            TitleServerClient.Apply(chosen);
            ContentBootstrap.Install(chosen.Mode == SourceMode.RemoteHttp, config);
            StartCoroutine(WaitForContent());
        }
        private IEnumerator WaitForContent()
        {
            while (!ContentBootstrap.Ready && ContentBootstrap.Error == null)
                yield return null;
            loading = false;
            if (ContentBootstrap.Error != null)
            {
                Open(false, ContentBootstrap.Error);
                yield break;
            }
            playing = true;
            Close();
            game.SetActive(true);
        }
        internal void Submit(LauncherSettings chosen)
        {
            if (loading)
                return;
            chosen.Save();
            if (!playing)
            {
                Begin(chosen);
                return;
            }
            Settings = chosen;
            LauncherSettings.Active.AudioOffsetMs = chosen.AudioOffsetMs;
            LauncherSettings.Active.TouchRadius = chosen.TouchRadius;
            LauncherSettings.Active.TouchOverlay = chosen.TouchOverlay;
            LauncherSettings.Active.AutoAime = chosen.AutoAime;
            LauncherSettings.Active.Nickname = chosen.Nickname;
            CabinetViewport.Select(chosen.Viewport);
            Close();
        }
        internal void Open(bool source, string error = null)
        {
            if (loading)
                return;
            if (!PanelOpen)
                oldCursor = Cursor.visible;
            PanelOpen = true;
            Cursor.visible = true;
            ui.Show(this, playing, source || !playing, error);
        }
        internal void Close()
        {
            if (PanelOpen)
                Cursor.visible = oldCursor;
            PanelOpen = false;
            ui.Hide(playing && Settings.CornerEntry, () => Open(false));
        }
        private void Update()
        {
            if (!playing || !Input.GetKeyDown(KeyCode.F10))
                return;
            if (PanelOpen)
                Close();
            else
                Open(false);
        }
    }
}
