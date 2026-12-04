#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using UnityEngine;

namespace Maimai.CrossPlatform.Core
{
    // Unity backs PlayerPrefs with browser storage. Only the synchronous preferences API is used here.
    public sealed class WebGlStorageBridge : IStorage
    {
        private const string Prefix = "maimai.amdaemon.";
        public bool IsReady { get; private set; }
        public bool IsBusy => false;
        public void Initialize() => IsReady = true;
        public bool TryRead(string key, out byte[] data)
        {
            data = null;
            if (!PlayerPrefs.HasKey(Prefix + key)) return false;
            try { data = Convert.FromBase64String(PlayerPrefs.GetString(Prefix + key)); }
            catch (FormatException) { return false; }
            return true;
        }
        public void Write(string key, byte[] data)
        {
            PlayerPrefs.SetString(Prefix + key, Convert.ToBase64String(data));
            PlayerPrefs.Save();
        }
        public void Delete(string key)
        {
            PlayerPrefs.DeleteKey(Prefix + key);
            PlayerPrefs.Save();
        }
    }
}
#endif
