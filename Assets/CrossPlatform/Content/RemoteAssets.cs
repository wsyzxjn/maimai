using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MAI2.Util;
using Manager;
using UnityEngine;

namespace Maimai.CrossPlatform.Content
{
    internal static class RemoteAssets
    {
        private static GameObject island, navigation, effect, templates;
        private static IContentProvider Provider => ContentProviderRegistry.Current;
        internal static void PrewarmSelection(AssetManager assets)
        {
            if (!GameContent.Remote) return;
            for (int i = 0; i < 2; i++)
            {
                var user = Singleton<UserDataManager>.Instance.GetUserData(i);
                if (!user.IsEntry) continue;
                int song = GameManager.SelectMusicID[i];
                if (Singleton<DataManager>.Instance.GetMusic(song) != null)
                {
                    assets.GetJacketTexture2D(song);
                    assets.GetJacketThumbTexture2D(song);
                }
                var detail = user.Detail;
                assets.GetIconTexture2D(i, detail.ViewIconID);
                assets.GetPlateTexture2D(detail.ViewPlateID);
                assets.GetFrameTexture2D(detail.ViewFrameID);
                assets.GetPartnerTexture2D(detail.EquipPartnerID);
            }
        }
        internal static string[] Names() => Provider.Manifest.Entries("images").Select(e => e.LogicalPath + ".ab").ToArray();
        internal static T Load<T>(string path) where T : Object
        {
            if (typeof(T) == typeof(GameObject))
            {
                if (path.StartsWith("navichara/prefab/"))
                {
                    if (!navigation)
                    {
                        navigation = Template("Navigation");
                        // UI_Navichara_00 mounts the shared rig below two centered RectTransforms.
                        var mount = (RectTransform)new GameObject("Null_UI_CMN_Derakkuma", typeof(RectTransform)).transform;
                        mount.SetParent(navigation.transform, false);
                        mount.anchoredPosition = new Vector2(-8, 238);
                        mount.localScale = new Vector3(.6f, .6f, 1);
                        var emotion = (RectTransform)new GameObject("Null_EFF_Emotion", typeof(RectTransform)).transform;
                        emotion.SetParent(navigation.transform, false);
                        emotion.anchoredPosition = new Vector2(0, 315);
                        emotion.localScale = new Vector3(1.1f, 1.1f, 1);
                        var mascot = Object.Instantiate(Resources.Load<GameObject>("common/prefabs/derakkuma/UI_CMN_Derakkuma"), mount, false);
                        navigation.AddComponent<NavigationCharacter>().InitializeFallback(mascot.GetComponent<Animator>(), emotion);
                    }
                    return navigation as T;
                }
                if (path.StartsWith("map/prefab/")) return (island ? island : island = Template("Island")) as T;
                if (path.StartsWith("specialeffect/prefab/")) return (effect ? effect : effect = Template("Effect")) as T;
                return null;
            }
            if (typeof(T) != typeof(Texture2D) && typeof(T) != typeof(Sprite)) return null;
            string key = Path.ChangeExtension(path, null);
            var images = Provider.Manifest.Document["images"];
            if (images == null) return null;
            if (images[key] == null)
            {
                // These flat names share a bundle in the SDEZ catalog.
                var jacket = Regex.Match(key, @"^(jacket(?:_s)?)/ui_jacket_(\d+)(_s)?$");
                var partner = Regex.Match(key, @"^partner/ui_partner(?:icon|result)?_(\d+)$");
                if (jacket.Success) key = $"{jacket.Groups[1]}/ui_jacket_{int.Parse(jacket.Groups[2].Value) % 10000:D6}{jacket.Groups[3]}";
                if (partner.Success)
                {
                    key = "partner/ui_partner_" + partner.Groups[1];
                    if (images[key] == null) key = "partner/ui_partnerresult_" + partner.Groups[1];
                }
            }
            if (images[key] == null) return null;
            var texture = Provider.RequestTexture(key + ".png");
            if (typeof(T) == typeof(Texture2D)) return texture as T;
            return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(.5f, .5f), 100, 0, SpriteMeshType.FullRect) as T;
        }
        private static GameObject Template(string name)
        {
            var obj = new GameObject(name, typeof(RectTransform));
            if (!templates)
            {
                templates = new GameObject("Remote prefab templates");
                templates.SetActive(false);
                Object.DontDestroyOnLoad(templates);
            }
            obj.transform.SetParent(templates.transform, false);
            return obj;
        }
    }
}
