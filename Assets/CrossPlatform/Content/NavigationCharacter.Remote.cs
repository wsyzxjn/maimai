using UnityEngine;

public partial class NavigationCharacter
{
	internal void InitializeFallback(Animator animator, Transform emotion)
	{
		_characterNaviAnimator = new[] { animator };
		_emotionObject = emotion;
		_animationLayerIndex = 4;
		const string dir = "common/animations/derakkuma/ui_navichara_00/";
		_default = Resources.Load<AnimationClip>(dir + "Navi_Default");
		_funStart = Resources.Load<AnimationClip>(dir + "Navi_Fun_Start");
		_funLoop = Resources.Load<AnimationClip>(dir + "Navi_Fun_Loop_01");
		_funEnd = Resources.Load<AnimationClip>(dir + "Navi_Fun_End");
		_sad = Resources.Load<AnimationClip>(dir + "Navi_Sad_02");
	}
}
