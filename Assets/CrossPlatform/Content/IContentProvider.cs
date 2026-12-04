using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Maimai.CrossPlatform.Content
{
    public enum ContentBackendMode { LocalSdezDirectory, HttpAssetService }

    public sealed class ContentResult<T> : CustomYieldInstruction
    {
        public bool IsDone { get; private set; }
        public bool IsSuccess { get; private set; }
        public bool IsCanceled { get; private set; }
        internal void Cancel() { IsCanceled = IsDone = true; }
        public string Error { get; private set; }
        public T Value { get; private set; }
        public override bool keepWaiting => !IsDone;
        public static ContentResult<T> Completed(T value) => new ContentResult<T> { Value = value, IsDone = true, IsSuccess = true };
        public static ContentResult<T> Failed(string error) => new ContentResult<T> { Error = error, IsDone = true };

        internal Task Completion { get; private set; } = Task.CompletedTask;
        internal T RequireValue() => IsSuccess ? Value : throw new InvalidOperationException(Error);
        internal Task Finish(Func<Task<T>> operation) => Completion = Observe(operation);
        private async Task Observe(Func<Task<T>> operation)
        {
            try { var value = await operation(); if (!IsCanceled) { Value = value; IsSuccess = true; } }
            catch (Exception ex) { if (!IsCanceled) Error = ex.Message; }
            finally { IsDone = true; }
        }
    }

    public readonly struct VideoSourceDescriptor
    {
        public readonly string UrlOrPath;
        public readonly bool HasAudioTrack, IsFallbackDummy;
        public VideoSourceDescriptor(string url, bool audio, bool dummy)
        { UrlOrPath = url; HasAudioTrack = audio; IsFallbackDummy = dummy; }
    }

    // Create and call on Unity's main thread. The caller owns the provider and its initialization coroutine.
    public interface IContentProvider : IDisposable
    {
        ContentBackendMode Mode { get; }
        ContentManifest Manifest { get; }
        bool IsInitialized { get; }
        float InitProgress { get; }
        string InitializationError { get; }
        IEnumerator InitializeAsync();
        IReadOnlyList<string> EnumerateLogicalFiles(string logicalSubDir, string fileNamePattern);
        bool TryReadTextImmediate(string logicalPath, out string text);
        ContentResult<string> LoadTextAsync(string logicalPath);
        ContentResult<byte[]> LoadBytesAsync(string logicalPath);
        Texture2D RequestTexture(string path);
        bool TryGetCachedTexture(string logicalAssetPath, out Texture2D texture);
        ContentResult<Texture2D> LoadTextureAsync(string logicalAssetPath);
        ContentResult<Sprite> LoadSpriteAsync(string logicalAssetPath);
        ContentResult<GameObject> LoadPrefabAsync(string logicalAssetPath);
        bool TryGetAudioCueInfo(string bankName, int cueId, out AudioCueInfo info);
        void CancelAudioClip(string bank, int cueId);
        bool TryGetCachedAudioClip(string bank, int cueId, out AudioClip clip);
        ContentResult<AudioClip> LoadAudioClipAsync(string bankName, int cueId);
        string GetAudioUrl(string bank, int cueId, string format = null);
        string GetMovieUrl(string movieKey, string format = null);
        ContentResult<VideoSourceDescriptor> ResolveVideoAsync(string movieKey);
        void ReleaseUnused(int targetTextureCacheBudgetMb = ContentCacheBudget.TextureMb, int targetAudioCacheBudgetMb = ContentCacheBudget.AudioMb);
    }

    public static class ContentProviderRegistry
    {
        public static IContentProvider Current { get; set; }
    }
}
