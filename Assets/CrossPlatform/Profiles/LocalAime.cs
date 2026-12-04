using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AMDaemon;
using MAI2.Util;
using Manager;
using Manager.UserDatas;
using Maimai.CrossPlatform.Core;
using Monitor.Entry;
using Net.VO.Mai2;
using Newtonsoft.Json;
using UnityEngine;
using UserOption = Manager.UserDatas.UserOption;

namespace Maimai.CrossPlatform.Profiles
{
    internal static class LocalAime
    {
        private sealed class Profile
        {
            public string Name = "LOCAL";
            public UserOption Options;
            public uint Rating;
            public Dictionary<int, UserScore>[] Scores;
        }
        private static IStorage storage;
        private static bool manualTapRequested;
        private static IStorage Storage
        {
            get
            {
                if (storage != null) return storage;
#if UNITY_WEBGL && !UNITY_EDITOR
                storage = new WebGlStorageBridge();
#else
                storage = new FileSystemStorage(Path.Combine(Application.persistentDataPath, "profiles"));
#endif
                storage.Initialize();
                return storage;
            }
        }
        internal static void RequestManualTap() => manualTapRequested = true;
        internal static bool Tap(EntryMonitor monitor)
        {
            if (monitor.IsDecide) return false;
            if (Launcher.LauncherBootstrap.PanelOpen) return false;
            if (CrossPlatformRuntimeConfig.Current.IsUseNetwork)
            {
                bool onlineTap = UnityEngine.Input.GetKeyDown(KeyCode.F4) || manualTapRequested ||
                                 (Launcher.LauncherSettings.Active.AutoAime && !Content.MediaTrace.Enabled);
                if (onlineTap && Aime.Units[0].IsBusy)
                {
                    manualTapRequested = false;
                    Maimai.CrossPlatform.Net.TitleServerClient.TryTapOnlineCard();
                }
                return false;
            }
            bool tap = UnityEngine.Input.GetKeyDown(KeyCode.F4) || manualTapRequested ||
                       (Launcher.LauncherSettings.Active.AutoAime && !Content.MediaTrace.Enabled);
#if UNITY_STANDALONE
            tap |= Controls.PlaythroughInput.LocalCardTap;
#endif
            if (!tap) return false;
            manualTapRequested = false;
            var card = Aime.ReadVirtualCard();
            if (card == null)
            {
                uint id = (uint)UnityEngine.Random.Range(1, int.MaxValue);
                if (!Aime.SetVirtualCard(id.ToString("D20"), id)) return false;
                card = Aime.ReadVirtualCard();
            }
            var user = Singleton<UserDataManager>.Instance.GetUserData(monitor.MonitorIndex);
            user.Initialize();
            user.SetEntry(true);
            user.SetActiveUser(true);
            user.UserType = UserData.UserIDType.Local;
            user.Detail.UserID = card.AimeId;
            user.Detail.AccessCode = card.AccessCode;
            user.OfflineId = card.AccessCode;
            Singleton<UserDataManager>.Instance.SetDefault(monitor.MonitorIndex);
            Singleton<UserDataManager>.Instance.SetGuestContentBit(monitor.MonitorIndex);
            string key = card.AimeId.ToString();
            var profile = Storage.TryRead(key, out var bytes) ? JsonConvert.DeserializeObject<Profile>(Encoding.UTF8.GetString(bytes)) : new Profile();
            user.Detail.UserName = Launcher.LauncherSettings.Active.Nickname;
            if (profile.Options != null) user.Option = profile.Options;
            if (profile.Scores != null)
            {
                user.ScoreDic = profile.Scores;
                for (int d = 0; d < profile.Scores.Length; d++)
                    foreach (var score in profile.Scores[d].Values)
                    {
                        var music = Singleton<DataManager>.Instance.GetMusic(score.id);
                        if (music != null && score.id < 100000) user.UpdateScore(score.id, d, score.achivement, (uint)music.version, score.combo);
                    }
                user.UpdateUserRate();
            }
            monitor.SetUserData(new UserPreviewResponseVO {userId = card.AimeId, userName = user.Detail.UserName, playerRating = (int)user.Detail.Rating,
                iconId = user.Detail.ViewIconID, partnerId = user.Detail.EquipPartnerID, frameId = user.Detail.ViewFrameID}, card.AccessCode, card.AccessCode);
            monitor.DecideEntry();
            if (Maimai.CrossPlatform.Content.MediaTrace.LogStages)
                UnityEngine.Debug.Log($"Local Aime entry scores={user.ScoreDic.Sum(d => d.Count)} rating={user.Detail.Rating} noteSpeed={user.Option.NoteSpeed}");
            return true;
        }
        internal static void Save(UserData user)
        {
            if (user.UserType != UserData.UserIDType.Local || !user.IsEntry) return;
            var profile = new Profile {Name = user.Detail.UserName, Options = user.Option, Scores = user.ScoreDic, Rating = user.Detail.Rating};
            Storage.Write(user.Detail.UserID.ToString(), Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(profile)));
            if (Maimai.CrossPlatform.Content.MediaTrace.LogStages)
                UnityEngine.Debug.Log($"Local Aime saved scores={user.ScoreDic.Sum(d => d.Count)} rating={profile.Rating} noteSpeed={user.Option.NoteSpeed}");
        }
    }
}
