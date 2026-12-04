#if UNITY_STANDALONE || UNITY_EDITOR
using System;
using System.Diagnostics;
using System.IO;
using SharpMP4.Builders;
using SharpMP4.Tracks;

namespace Maimai.CrossPlatform.Media
{
    internal static class CriMovie
    {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
        [System.Runtime.InteropServices.DllImport("/System/Library/Frameworks/VideoToolbox.framework/VideoToolbox")]
        private static extern void VTRegisterSupplementalVideoDecoderIfAvailable(uint codecType);
#endif
        internal static void EnableDecoder()
        {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            VTRegisterSupplementalVideoDecoderIfAvailable(0x76703039); // 'vp09'
#endif
        }
        internal static void Remux(string source, string target)
        {
            var stream = new UsmVp9();
            using var output = File.Create(target);
            using var mux = new Mp4Builder(new SingleStreamOutput(output));
            VP9Track track = null;
            int count = 0;
            stream.Read(source, (packet, offset, length, pts, _) =>
            {
                if (pts != count++) throw new InvalidDataException("Expected constant frame rate SDEZ IVF");
                if (track == null)
                {
                    track = new VP9Track((uint)stream.Rate, stream.Scale);
                    mux.AddTrack(track);
                }
                mux.ProcessTrackSample(track.TrackID, new ArraySegment<byte>(packet, offset, length), stream.Scale);
            });
            mux.FinalizeMedia();
        }
    }
}
#endif
