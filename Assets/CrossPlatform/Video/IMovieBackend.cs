using System;
using UnityEngine;

namespace Maimai.CrossPlatform.Video
{
    public enum MovieSlotState { Stop, ReadyForRendering, Playing, Paused, PlayEnd }

    // One instance owns all slots and materials of ONE MovieController.
    public interface IMovieBackend : IDisposable
    {
        void CreateMoviePlayer(int maxNum);
        // Pass resolved content paths. Only special movies enable the movie audio track.
        void SetMusicMovie(int slot, string path);
        void SetMovieFile(int slot, string path);
        void SetSpecialMovieFile(int slot, string path);
        bool SetCommercialMovieFile(int slot, string path);
        MovieSlotState GetState(int slot);
        bool IsMoviePrepare(int slot);
        bool IsMoviePlaying(int slot);
        void Play(int slot, int frame = 2);
        void Pause(int slot, bool pauseFlag);
        void Stop(int slot);
        // The legacy SetSeekFrame accepts milliseconds and leaves playback paused on a frame.
        void SetSeekFrame(int slot, double msec);
        ulong GetTime(int slot);
        long GetFrame(int slot);
        uint GetMovieWidth(int slot);
        uint GetMovieHeight(int slot);
        bool IsEnd(int slot);
        void SetLoop(int slot, bool loop);
        Material GetMaterial(int slot);
    }
}
