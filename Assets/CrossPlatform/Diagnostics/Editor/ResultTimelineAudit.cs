using System.Collections.Generic;
using Timeline;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

public static class ResultTimelineAudit
{
    public static void Run()
    {
        var prefab = Resources.Load<GameObject>("Process/Result/ResultProcess");
        var director = prefab.GetComponentInChildren<PlayableDirector>(true);

        int checkedTargets = 0;
        for (int player = 1; player <= 2; player++)
        {
            var timeline = Resources.Load<TimelineAsset>($"Process/Result/Timelines/Result0{player}");
            var tracks = new Queue<TrackAsset>(timeline.GetRootTracks());
            while (tracks.Count > 0)
            {
                var track = tracks.Dequeue();
                foreach (var child in track.GetChildTracks()) tracks.Enqueue(child);
                foreach (var clip in track.GetClips())
                {
                    if (!(clip.asset is TimeControlAsset control)) continue;
                    if (!control.TargetObject && !control.Target.Resolve(director))
                        throw new BuildFailedException($"Unresolved {timeline.name}/{track.name}/{clip.displayName}");
                    checkedTargets++;
                }
            }
        }
        UnityEngine.Debug.Log($"Validated {checkedTargets} result Timeline control targets on the result director.");
    }
}
