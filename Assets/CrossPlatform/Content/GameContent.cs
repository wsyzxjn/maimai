using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using Manager;
using Manager.MaiStudio;
using MAI2.Util;

namespace Maimai.CrossPlatform.Content
{
    internal static class GameContent
    {
        internal static bool Remote => ContentProviderRegistry.Current?.Mode == ContentBackendMode.HttpAssetService;
        private static IContentProvider Provider => ContentProviderRegistry.Current;
        private static string Key(string path) => path.Replace('\\', '/').TrimStart('/');
        internal static string[] Files(string directory, string name, SearchOption depth)
        {
            if (!Remote) return Directory.Exists(directory) ? Directory.GetFiles(directory, name, depth) : Array.Empty<string>();
            var files = Provider.EnumerateLogicalFiles(Key(directory), name);
            if (depth == SearchOption.AllDirectories) return files.ToArray();
            return files.Where(p => string.Equals(Path.GetDirectoryName(p)?.Replace('\\', '/'), Key(directory).TrimEnd('/'), StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        internal static bool Exists(string path)
        {
            if (!Remote) return File.Exists(path);
            if (string.IsNullOrEmpty(path)) return false;
            if (path.EndsWith(".ma2", StringComparison.OrdinalIgnoreCase))
                return Provider.Manifest.Document["charts"]?[Path.GetFileNameWithoutExtension(path).ToLowerInvariant()] != null;
#if UNITY_WEBGL && !UNITY_EDITOR
            if (((HttpContentProvider)Provider).HasTable(Key(path))) return true;
#endif
            return Provider.TryReadTextImmediate(Key(path), out _);
        }
        internal static void ReadXml(XmlDocument doc, string path)
        {
            if (!Remote) doc.Load(path);
            else if (Provider.TryReadTextImmediate(Key(path), out var text)) doc.LoadXml(text);
            else throw new FileNotFoundException("Missing XML in HTTP archive", path);
        }
        private static class TableSerializer<T>
        {
            internal static readonly XmlSerializer Instance = new XmlSerializer(typeof(T));
        }
        internal static T ReadTable<T>(string path)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (prepared.Remove(Key(path), out var value) && value is T table) return table;
#endif
            if (!Remote)
            {
                using var stream = File.OpenRead(path);
                return (T)TableSerializer<T>.Instance.Deserialize(stream);
            }
            if (!Provider.TryReadTextImmediate(Key(path), out var text))
                throw new FileNotFoundException("Missing XML in HTTP archive", path);
            using var reader = new StringReader(text);
            return (T)TableSerializer<T>.Instance.Deserialize(reader);
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        private static readonly Dictionary<string, object> prepared = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        // DataManager reads these catalogs once per startup. NoteCreateLoad, LoadMovieCheckData,
        // slide tables and root configuration still require their original XML synchronously.
        private static readonly HashSet<string> startupCatalogs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Title.xml", "Icon.xml", "Frame.xml", "Plate.xml", "MapTreasure.xml", "Chara.xml", "Map.xml", "MapBonusMusic.xml"
        };
        internal static System.Collections.IEnumerator PrepareWebTables()
        {
            var serializers = new Dictionary<string, XmlSerializer>();
            var baseType = typeof(Manager.MaiStudio.Serialize.SerializeBase);
            double deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + .012;
            prepared.Clear();
            var http = (HttpContentProvider)Provider;
            var restore = http.RestoreTablesIfNeeded();
            yield return restore;
            restore.RequireValue();
            long released = 0;
            foreach (string path in http.TableFiles.Keys.ToArray())
            {
                if (!path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using var stream = new MemoryStream(http.TableFiles[path], false);
                    using var reader = XmlReader.Create(stream);
                    reader.MoveToContent();
                    string root = reader.LocalName;
                    if (!serializers.TryGetValue(root, out var serializer))
                    {
                        var type = baseType.Assembly.GetType(baseType.Namespace + "." + root);
                        serializer = type != null && baseType.IsAssignableFrom(type) ? new XmlSerializer(type) : null;
                        serializers.Add(root, serializer);
                    }
                    if (serializer != null)
                    {
                        prepared[path] = serializer.Deserialize(reader);
                        if (startupCatalogs.Contains(Path.GetFileName(path)))
                            released += http.ReleaseTable(path);
                    }
                }
                catch (InvalidOperationException ex) { UnityEngine.Debug.LogWarning(path + ": " + ex.GetBaseException().Message); }
                catch (XmlException ex) { UnityEngine.Debug.LogWarning(path + ": " + ex.Message); }
                if (UnityEngine.Time.realtimeSinceStartupAsDouble >= deadline)
                {
                    yield return null;
                    deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + .012;
                }
            }
            yield return null;
            GC.Collect();
            if (MediaTrace.LogStages) UnityEngine.Debug.Log($"Released {released} bytes of startup XML");
        }
#endif
        internal static bool ReadChart(string path, NotesRecord record) => Provider.TryReadTextImmediate(Path.GetFileName(path), out var text) && record.loadStr(text);
        internal static IEnumerable<ContentResult<string>> SelectedCharts()
        {
            var seen = new HashSet<string>();
            for (int i = 0; i < 2; ++i)
            {
                int id = GameManager.SelectMusicID[i], difficulty = GameManager.SelectDifficultyID[i];
                var music = Singleton<DataManager>.Instance.GetMusic(id);
                if (!GameManager.IsTutorial && (music == null || difficulty < 0 || difficulty >= music.notesData.Count)) continue;
                string path = GameManager.IsTutorial ? $"{id:D6}_{difficulty:D2}.ma2" : music?.notesData[difficulty]?.file.path;
                if (string.IsNullOrEmpty(path)) continue;
                if (music?.utagePlayStyle == UtagePlayStyle.DoublePlayerScore) path = path.Replace(".ma2", i == 0 ? "_L.ma2" : "_R.ma2");
                string key = Path.GetFileName(path);
                if (seen.Add(key) && Exists(key)) yield return Provider.LoadTextAsync(key);
            }
        }
    }

    // NotesReader is synchronous. Hold the owning process until each selected chart is in the provider cache.
    internal sealed class ChartPreparation
    {
        private Action start;
        private ContentResult<string>[] requests;
        private float retryAt;

        internal void Begin(Action onReady)
        {
            if (!GameContent.Remote) { onReady(); return; }
            start = onReady;
            requests = GameContent.SelectedCharts().ToArray();
        }
        internal bool Ready()
        {
            if (start == null) return true;
            if (UnityEngine.Time.unscaledTime < retryAt) return false;
            if (requests == null) requests = GameContent.SelectedCharts().ToArray();
            foreach (var request in requests)
            {
                if (!request.IsDone) return false;
                if (!request.IsSuccess)
                {
                    UnityEngine.Debug.LogWarning("Retrying HTTP chart: " + request.Error);
                    retryAt = UnityEngine.Time.unscaledTime + 2f;
                    requests = null;
                    return false;
                }
            }
            var onReady = start;
            start = null;
            requests = null;
            onReady();
            return true;
        }
    }
}
