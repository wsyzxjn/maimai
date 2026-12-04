#if UNITY_STANDALONE || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CriWareLibrary;
using VGAudio.Codecs.CriAdx;
using VGAudio.Codecs.CriHca;
using VGAudio.Containers.Adx;
using VGAudio.Containers.Hca;
using VGAudio.Formats.Pcm16;

namespace Maimai.CrossPlatform.Media
{
    internal sealed class CriAudioBank
    {
        // Serialized CriWareInitializer.decrypterConfig.key in the SDEZ 1.70 player.
        internal const ulong PlaybackKey = SdezPlaybackSettings.Key;
        // Uniform headroom keeps boosted cues (e.g. SE_GAME_ANSWER at 1.64x) unclipped in Unity PCM16 AudioClips.
        internal const float MixHeadroom = 0.60f;
        private const ushort NoIndex = 0xFFFF;
        private const int OpCategory = 65;
        private const int OpVolume100 = 87;
        private const int OpStartTime = 999;
        private const int OpPlayNote = 2000;
        private const int OpWaitMs = 2001;

        private static readonly Dictionary<string, Dictionary<uint, float>> CategoryGainCache =
            new Dictionary<string, Dictionary<uint, float>>(StringComparer.OrdinalIgnoreCase);
        private static readonly object CategoryCacheLock = new object();
        private static readonly Dictionary<uint, float> DefaultCategoryGains = new Dictionary<uint, float>
        {
            { 4u, 0.71f }, // SE
            { 5u, 0.75f }, // Voice
            { 6u, 0.70f }, // Credit
        };

        internal sealed class WaveRef
        {
            internal string Path;
            internal long Offset;
            internal int Size;
            internal ushort Subkey;
        }

        internal sealed class Layer
        {
            internal string Path;
            internal long Offset;
            internal int Size, DelayMs;
            internal ushort Subkey;
            internal float Gain = 1f;
        }

        internal sealed class Entry
        {
            internal string Path;
            internal long Offset;
            internal int Size, StartMs, EndMs;
            internal ushort Subkey;
            internal float Gain = 1f;
            internal Layer[] Layers;
        }
        private readonly Dictionary<int, Entry> entries = new Dictionary<int, Entry>();
        internal CriAudioBank(string acb, string awb)
        {
            var categoryGains = LoadCategoryGains(acb);
            using (var stream = File.OpenRead(acb))
            {
                var root = new UtfTable(stream, 0);
                stream.Position = 0;

                var parser = new AcbParser(stream);
                var waveMap = parser.CueIdToWaveMap.ToLookup(p => p.Item1, p => p.Item2);
                var external = awb == null ? null : ReadWaves(awb, 0);
                Dictionary<int, WaveRef> embedded = null;
                if (root.Query(0, "AwbFile", out VLData inner) && inner.Size != 0)
                    embedded = ReadWaves(acb, inner.Offset);
                var waves = root.OpenSubtable("WaveformTable");
                var sequences = TryOpenSubtable(root, "SequenceTable");
                var seqCommands = TryOpenSubtable(root, "SeqCommandTable");
                var tracks = TryOpenSubtable(root, "TrackTable");
                var trackCommands = TryOpenSubtable(root, "TrackCommandTable");
                var trackEvents = TryOpenSubtable(root, "TrackEventTable");
                var synths = TryOpenSubtable(root, "SynthTable");
                var synthCommands = TryOpenSubtable(root, "SynthCommandTable");
                var names = parser.CueNames.ToDictionary(n => parser.Cues[n.CueIndex].Id, n => n.Name);
                foreach (var cue in parser.Cues)
                {
                    var candidates = waveMap[cue.Id];
                    var wave = candidates.OrderBy(w => w.Streaming).ThenBy(w => w.Id).FirstOrDefault();
                    names.TryGetValue(cue.Id, out var name);
                    int start = 0, end = 0;
                    float seqGain = 1f;
                    if (cue.ReferenceType == 3 && sequences != null && cue.ReferenceIndex < sequences.Rows)
                        seqGain = ReadCommandGain(sequences, cue.ReferenceIndex, seqCommands, categoryGains);

                    if (name == "Preview" && waves.Rows == 1)
                    {
                        PreviewInterval(root, cue.ReferenceIndex, out start, out end);
                        wave.Streaming = Value<byte>(waves, 0, "Streaming");
                        wave.Id = Value<ushort>(waves, 0, wave.Streaming == 0 ? "MemoryAwbId" : "StreamAwbId");
                        // Preview cues in music*.acb reference the main cue's sequence gain when missing their own op 87.
                        if (Math.Abs(seqGain - 1f) < 1e-4f && sequences != null && sequences.Rows > 0)
                            seqGain = ReadCommandGain(sequences, 0, seqCommands, categoryGains);
                        var previewSource = wave.Streaming == 0 ? embedded : external;
                        if (previewSource == null || !previewSource.TryGetValue(wave.Id, out var previewData)) continue;
                        entries.Add(checked((int)cue.Id), new Entry
                        {
                            Path = previewData.Path,
                            Offset = previewData.Offset,
                            Size = previewData.Size,
                            Subkey = previewData.Subkey,
                            StartMs = start,
                            EndMs = end,
                            Gain = seqGain
                        });
                        continue;
                    }

                    if (cue.ReferenceType == 3 && sequences != null && tracks != null && trackEvents != null &&
                        synths != null && cue.ReferenceIndex < sequences.Rows)
                    {
                        var layers = ResolveSequenceLayers(
                            sequences, cue.ReferenceIndex, seqGain,
                            tracks, trackCommands, trackEvents,
                            synths, synthCommands, waves,
                            embedded, external);
                        if (layers.Count > 0)
                        {
                            var primary = layers[0];
                            entries.Add(checked((int)cue.Id), new Entry
                            {
                                Path = primary.Path,
                                Offset = primary.Offset,
                                Size = primary.Size,
                                Subkey = primary.Subkey,
                                Gain = primary.Gain,
                                Layers = layers.Count > 1 ? layers.ToArray() : null
                            });
                            continue;
                        }
                    }

                    if (!candidates.Any()) continue;
                    var source = wave.Streaming == 0 ? embedded : external;
                    if (source == null || !source.TryGetValue(wave.Id, out var data)) continue;
                    entries.Add(checked((int)cue.Id), new Entry
                    {
                        Path = data.Path,
                        Offset = data.Offset,
                        Size = data.Size,
                        Subkey = data.Subkey,
                        StartMs = start,
                        EndMs = end,
                        Gain = seqGain
                    });
                }
            }
        }
        private static Dictionary<uint, float> LoadCategoryGains(string acbPath)
        {
            string dir = Path.GetDirectoryName(acbPath) ?? "";
            lock (CategoryCacheLock)
            {
                if (CategoryGainCache.TryGetValue(dir, out var cached))
                    return cached;
            }

            var gains = new Dictionary<uint, float>(DefaultCategoryGains);
            string acfPath = Path.Combine(dir, "Mai2.acf");
            if (File.Exists(acfPath))
            {
                try
                {
                    using (var stream = File.OpenRead(acfPath))
                    {
                        var root = new UtfTable(stream, 0);
                        var categories = TryOpenSubtable(root, "CategoryTable");
                        var commands = TryOpenSubtable(root, "CommandTable");
                        if (categories != null && commands != null)
                        {
                            gains.Clear();
                            for (int row = 0; row < categories.Rows; row++)
                            {
                                if (!categories.Query(row, "Id", out uint catId)) continue;
                                float gain = ReadCommandGain(categories, row, commands, null);
                                if (Math.Abs(gain - 1f) > 1e-4f)
                                    gains[catId] = gain;
                            }
                        }
                    }
                }
                catch
                {
                    gains = new Dictionary<uint, float>(DefaultCategoryGains);
                }
            }

            lock (CategoryCacheLock)
                CategoryGainCache[dir] = gains;
            return gains;
        }
        private static UtfTable TryOpenSubtable(UtfTable root, string field)
        {
            if (!root.Query(0, field, out VLData data) || data.Size == 0)
                return null;
            return root.OpenSubtable(field);
        }
        private static float ReadCommandGain(UtfTable ownerTable, int row, UtfTable commandTable, Dictionary<uint, float> categoryGains)
        {
            if (commandTable == null || !ownerTable.Query(row, "CommandIndex", out ushort cmdIdx) ||
                cmdIdx == NoIndex || cmdIdx >= commandTable.Rows)
                return 1f;
            byte[] command = Blob(commandTable, cmdIdx, "Command");
            float gain = 1f;
            for (int index = 0; index + 3 <= command.Length; )
            {
                int op = (command[index] << 8) | command[index + 1];
                int size = command[index + 2];
                index += 3;
                if (op == 0 && size == 0) break;
                if (index + size > command.Length) break;
                if (op == OpVolume100 && size == 2)
                {
                    int vol100 = (command[index] << 8) | command[index + 1];
                    gain *= vol100 / 100f;
                }
                else if (op == OpCategory && categoryGains != null && size >= 4)
                {
                    for (int pos = 0; pos + 4 <= size; pos += 4)
                    {
                        uint catId = (uint)((command[index + pos] << 24) | (command[index + pos + 1] << 16) |
                                            (command[index + pos + 2] << 8) | command[index + pos + 3]);
                        if (categoryGains.TryGetValue(catId, out float catGain))
                            gain *= catGain;
                    }
                }
                index += size;
            }
            return gain;
        }
        private static List<Layer> ResolveSequenceLayers(
            UtfTable sequences, int seqRow, float seqGain,
            UtfTable tracks, UtfTable trackCommands, UtfTable trackEvents,
            UtfTable synths, UtfTable synthCommands, UtfTable waves,
            Dictionary<int, WaveRef> embedded, Dictionary<int, WaveRef> external)
        {
            var layers = new List<Layer>(2);
            byte[] trackBytes = Blob(sequences, seqRow, "TrackIndex");
            for (int pos = 0; pos + 2 <= trackBytes.Length; pos += 2)
            {
                int trackIndex = (trackBytes[pos] << 8) | trackBytes[pos + 1];
                if (trackIndex >= tracks.Rows) continue;
                float trackGain = seqGain * ReadCommandGain(tracks, trackIndex, trackCommands, null);
                if (!tracks.Query(trackIndex, "EventIndex", out ushort eventIndex) || eventIndex >= trackEvents.Rows)
                    continue;
                byte[] command = Blob(trackEvents, eventIndex, "Command");
                int delayMs = 0;
                for (int index = 0; index + 3 <= command.Length; )
                {
                    int op = (command[index] << 8) | command[index + 1];
                    int size = command[index + 2];
                    index += 3;
                    if (op == 0 && size == 0) break;
                    if (index + size > command.Length) break;
                    if (op == OpWaitMs && size == 4)
                    {
                        int waitMs = (command[index] << 24) | (command[index + 1] << 16) |
                                     (command[index + 2] << 8) | command[index + 3];
                        if (waitMs > 0) delayMs += waitMs;
                    }
                    else if (op == OpPlayNote && size == 4)
                    {
                        int refType = (command[index] << 8) | command[index + 1];
                        int refIndex = (command[index + 2] << 8) | command[index + 3];
                        if (refType == 2 && refIndex < synths.Rows)
                        {
                            float synthGain = trackGain * ReadCommandGain(synths, refIndex, synthCommands, null);
                            byte[] refItems = Blob(synths, refIndex, "ReferenceItems");
                            for (int itemPos = 0; itemPos + 4 <= refItems.Length; itemPos += 4)
                            {
                                int itemType = (refItems[itemPos] << 8) | refItems[itemPos + 1];
                                int itemIndex = (refItems[itemPos + 2] << 8) | refItems[itemPos + 3];
                                if (itemType != 1 || itemIndex >= waves.Rows) continue;
                                byte streaming = Value<byte>(waves, itemIndex, "Streaming");
                                ushort waveId = Value<ushort>(waves, itemIndex, streaming == 0 ? "MemoryAwbId" : "StreamAwbId");
                                var source = streaming == 0 ? embedded : external;
                                if (source == null || !source.TryGetValue(waveId, out var data)) continue;
                                layers.Add(new Layer
                                {
                                    Path = data.Path,
                                    Offset = data.Offset,
                                    Size = data.Size,
                                    Subkey = data.Subkey,
                                    DelayMs = delayMs,
                                    Gain = synthGain
                                });
                            }
                        }
                    }
                    index += size;
                }
            }
            return layers;
        }
        private static Dictionary<int, WaveRef> ReadWaves(string path, long offset)
        {
            using (var bank = new AwbReader(File.OpenRead(path), offset))
                return bank.Waves.ToDictionary(w => w.WaveId, w => new WaveRef { Path = path, Offset = offset + w.Offset,
                    Size = checked((int)w.Length), Subkey = bank.Subkey });
        }
        private static T Value<T>(UtfTable table, int row, string field) => table.Query(row, field, out T value)
            ? value : throw new InvalidDataException("Missing CRI field " + field);
        private static byte[] Blob(UtfTable table, int row, string field)
        {
            var data = Value<VLData>(table, row, field);
            table.Stream.Position = data.Offset;
            return new BinaryReader(table.Stream).ReadBytes(checked((int)data.Size));
        }
        private static void PreviewInterval(UtfTable root, int sequence, out int start, out int end)
        {
            var tracks = Blob(root.OpenSubtable("SequenceTable"), sequence, "TrackIndex");
            int track = tracks[0] << 8 | tracks[1];
            int index = Value<ushort>(root.OpenSubtable("TrackTable"), track, "EventIndex");
            var command = Blob(root.OpenSubtable("TrackEventTable"), index, "Command");
            start = end = 0;
            for (int i = 0; i + 3 <= command.Length; i += 3 + command[i + 2])
            {
                int op = command[i] << 8 | command[i+1];
                if (command[i+2] != 4 || (op != 999 && op != 2001)) continue;
                int ms = command[i+3] << 24 | command[i+4] << 16 | command[i+5] << 8 | command[i+6];
                if (op == 999) start = ms; else end = ms;
            }
            if (end <= start) throw new InvalidDataException("Invalid CRI preview interval");
        }
        internal Entry Get(int id) => entries.TryGetValue(id, out var e) ? e : throw new InvalidDataException("Unresolved cue " + id);
        internal static (float[] Samples, int Channels, int Rate) ReadSamples(Entry entry)
        {
            if (entry.Layers != null && entry.Layers.Length > 1)
                return ReadLayeredSamples(entry.Layers);
            var pcm = Decode(entry.Path, entry.Offset, entry.Size, entry.Subkey);
            int start = checked((int)((long)entry.StartMs * pcm.SampleRate / 1000));
            int end = entry.EndMs == 0 ? pcm.SampleCount : checked((int)((long)entry.EndMs * pcm.SampleRate / 1000));
            if (start < 0 || end > pcm.SampleCount || start >= end) throw new InvalidDataException("Cue exceeds decoded audio");
            int channels = pcm.ChannelCount;
            float scale = (entry.Gain * MixHeadroom) / 32768f;
            var samples = new float[checked((end - start) * channels)];
            for (int ch = 0; ch < channels; ch++)
            {
                var source = pcm.Channels[ch];
                for (int i = start, dest = ch; i < end; i++, dest += channels) samples[dest] = source[i] * scale;
            }
            return (samples, channels, pcm.SampleRate);
        }
        private static (float[] Samples, int Channels, int Rate) ReadLayeredSamples(Layer[] layers)
        {
            var decoded = new Pcm16Format[layers.Length];
            int outChannels = 1;
            int outRate = 0;
            int totalFrames = 0;
            for (int index = 0; index < layers.Length; index++)
            {
                var layer = layers[index];
                var pcm = Decode(layer.Path, layer.Offset, layer.Size, layer.Subkey);
                decoded[index] = pcm;
                if (outRate == 0) outRate = pcm.SampleRate;
                if (pcm.ChannelCount > outChannels) outChannels = pcm.ChannelCount;
                int delayFrames = checked((int)((long)layer.DelayMs * outRate / 1000));
                int endFrame = delayFrames + pcm.SampleCount;
                if (endFrame > totalFrames) totalFrames = endFrame;
            }
            if (totalFrames <= 0 || outRate <= 0)
                throw new InvalidDataException("Layered cue has no audio samples");
            var mixed = new float[checked(totalFrames * outChannels)];
            for (int index = 0; index < layers.Length; index++)
            {
                var layer = layers[index];
                var pcm = decoded[index];
                int delayFrames = checked((int)((long)layer.DelayMs * outRate / 1000));
                float scale = (layer.Gain * MixHeadroom) / 32768f;
                int srcChannels = pcm.ChannelCount;
                for (int ch = 0; ch < outChannels; ch++)
                {
                    var source = pcm.Channels[ch < srcChannels ? ch : 0];
                    int dest = delayFrames * outChannels + ch;
                    for (int frame = 0; frame < pcm.SampleCount; frame++, dest += outChannels)
                        mixed[dest] += source[frame] * scale;
                }
            }
            return (mixed, outChannels, outRate);
        }
        internal static Pcm16Format Decode(Entry entry) => Decode(entry.Path, entry.Offset, entry.Size, entry.Subkey);
        private static Pcm16Format Decode(string path, long offset, int size, ushort subkey)
        {
            byte[] audio;
            using (var r = new BinaryReader(File.OpenRead(path))) { r.BaseStream.Position = offset; audio = r.ReadBytes(size); }
            ulong key = PlaybackKey;
            if (subkey != 0) key *= ((ulong)subkey << 16) | (ushort)(~subkey + 2);
            if (audio[0] == 0x80 && audio[1] == 0)
                return new AdxReader { EncryptionKey = audio[19] == 9 ? new CriAdxKey(key) : null }.ReadFormat(audio).ToPcm16();
            var reader = new HcaReader();
            if (reader.ReadMetadata(new MemoryStream(audio)).Hca.EncryptionType == 56) reader.EncryptionKey = new CriHcaKey(key);
            return reader.ReadFormat(audio).ToPcm16();
        }
    }
}
#endif
