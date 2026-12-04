using System;
using System.Collections;
using Maimai.CrossPlatform.Audio;
using Maimai.CrossPlatform.Video;
using UnityEngine;

namespace Maimai.CrossPlatform.Content
{
    internal static class ContentBootstrap
    {
        internal static bool Ready { get; private set; }

        internal static string Error { get; private set; }
        internal static void Install(bool remote, ContentProviderConfig config)
        {
            Ready = false;
            Error = null;
            try
            {
                IContentProvider provider;
#if UNITY_EDITOR || UNITY_STANDALONE
                provider = remote
                    ? (IContentProvider)new HttpContentProvider(config) : new LocalDirectoryContentProvider(config, useMediaProxy:
                        Array.Exists(Environment.GetCommandLineArgs(), a => a.StartsWith("--content-server=", StringComparison.Ordinal)) ||
                        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MAIMAI_CONTENT_SERVER_URL")));
#else
                provider = new HttpContentProvider(config);
#endif
                ContentProviderRegistry.Current = provider;
                SoundBackendRegistry.Current = new UnityAudioSoundBackend(provider);
                MovieBackendRegistry.Create = () => new UnityVideoPlayerBackend(provider);
                CoroutineHandler.StartStaticCoroutine(Initialize(provider));
            }
            catch (Exception ex) { Error = ex.Message; }
        }

        private static IEnumerator Initialize(IContentProvider provider)
        {
            var init = CoroutineHandler.StartStaticCoroutine(provider.InitializeAsync());
            double deadline = Time.realtimeSinceStartupAsDouble + 30;
            while (!provider.IsInitialized && provider.InitializationError == null && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            if (!provider.IsInitialized)
            {
                CoroutineHandler.instance.StopCoroutine(init);
                provider.Dispose();
                string error = provider.InitializationError ?? "initialization timed out";
                if (provider.Mode == ContentBackendMode.HttpAssetService)
                    Error = error;
                else UsePlaceholders(error);
            }
            else
            {
                if (MediaTrace.LogStages)
                    UnityEngine.Debug.Log($"Content ready: {provider.Mode}");
                Ready = true;
            }
        }

        private static void UsePlaceholders(string reason)
        {
            SoundBackendRegistry.Current = new DspClockSilentSoundBackend();
            MovieBackendRegistry.Create = () => new NullClockMovieBackend();
            UnityEngine.Debug.LogWarning("Content offline, using silent audio and black video: " + reason);
            Ready = true;
        }
    }
}
