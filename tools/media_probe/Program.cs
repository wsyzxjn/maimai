using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Maimai.CrossPlatform.Media;

if (args.Length == 3 && (args[0] == "webm" || args[0] == "mp4"))
{
    var timer = Stopwatch.StartNew();
    if (args[0] == "webm") WebmMux.Write(args[1], args[2]);
    else CriMovie.Remux(args[1], args[2]);
    Console.WriteLine($"{args[2]} {timer.Elapsed.TotalMilliseconds:F2} ms");
    return 0;
}
if (args.Length != 5 || args[0] != "audio")
{
    Console.Error.WriteLine("audio <bank.acb> <bank.awb|-> <cue-id> <pcm16le-file>\n(webm|mp4) <movie.dat> <output-file>");
    return 2;
}
var bank = new CriAudioBank(args[1], args[2] == "-" ? null : args[2]);
var entry = bank.Get(int.Parse(args[3]));
var pcm = CriAudioBank.ReadSamples(entry);
using (var writer = new BinaryWriter(File.Create(args[4])))
    foreach (var sample in pcm.Samples) writer.Write(checked((short)(sample * 32768)));
Console.WriteLine(JsonSerializer.Serialize(new { pcm.Rate, pcm.Channels, Frames = pcm.Samples.Length / pcm.Channels }));
return 0;
