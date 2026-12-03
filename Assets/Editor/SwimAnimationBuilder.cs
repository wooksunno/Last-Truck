using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// 수영 모션 만들기: 프로젝트에 수영 클립이 없어서 휴머노이드 근육 곡선으로 직접 만든다.
///  - Swim_Crawl  : 앞으로 헤엄 (자유형 팔 젓기 + 발차기). 몸을 눕히는 건 NetworkPlayerMovement가 모델을 기울여서 한다.
///  - Swim_Tread  : 제자리 헤엄 (선 채로 팔 휘젓기 + 다리 자전거 차기).
/// 기본 자세(손가락·뿌리 위치 등)는 KayKit Idle_A 첫 프레임을 그대로 쓰고, 움직이는 근육만 덮어쓴다.
/// 플레이어 애니메이터(ChibiCharacter_Controler_BlackSmith_2)에 Swim / SwimIdle 상태를 넣고,
/// 물보라·물결 묶음(Resources/Water/SwimFx.asset)도 만든다.
/// </summary>
public static class SwimAnimationBuilder
{
    const string Folder = "Assets/LastTruck/Animations/Swim";
    const string CrawlPath = Folder + "/Swim_Crawl.anim";
    const string TreadPath = Folder + "/Swim_Tread.anim";
    const string IdlePath = "Assets/KayKit/Characters/Animations/Animations/Rig_Medium/General/Idle_A.anim";
    const string ControllerPath = "Assets/LastTruck/PolyOne/Chibi Character/Animation/Controler/ChibiCharacter_Controler_BlackSmith_2.controller";
    const string FxPath = "Assets/Resources/Water/SwimFx.asset";
    const string ParticleFolder = "Assets/Stylized Water 3/Prefabs/Particles/";

    const float Fps = 30f;
    const float CrawlPeriod = 1.1f;   // 양팔 한 번씩 젓는 데 걸리는 시간 (1배속)
    const float TreadPeriod = 1.6f;

    [MenuItem("Tools/Last Truck/Swim: Build Animations")]
    static void BuildMenu()
    {
        var sb = new StringBuilder();
        Build(sb);
        Debug.Log(sb.ToString());
    }

    public static void Build(StringBuilder sb)
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/LastTruck/Animations", "Swim");

        var idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(IdlePath);
        if (idle == null) { sb.AppendLine("Idle_A 없음: " + IdlePath); return; }
        var basePose = new Dictionary<string, float>();
        foreach (EditorCurveBinding b in AnimationUtility.GetCurveBindings(idle))
            basePose[b.propertyName] = AnimationUtility.GetEditorCurve(idle, b).Evaluate(0f);

        AnimationClip crawl = MakeClip(CrawlPath, basePose, CrawlPeriod, CrawlPose);
        AnimationClip tread = MakeClip(TreadPath, basePose, TreadPeriod, TreadPose);
        sb.AppendLine("clips: " + crawl.name + " " + crawl.length.ToString("F2") + "s, " + tread.name + " " + tread.length.ToString("F2") + "s");

        AddStates(sb, crawl, tread);
        MakeFx(sb);
        AssetDatabase.SaveAssets();
    }

    // ------------------------------------------------------------------ 자세 (φ = 0~1 한 주기)

    // 자유형 팔 한쪽: (φ, 팔 아래-위, 팔 앞-뒤, 팔꿈치 펴기, 어깨 들기)
    // 몸이 엎드린 자세에서: "위" = 머리 앞쪽(나아가는 방향), "앞" = 물 아래쪽, "뒤" = 하늘 쪽(물 밖으로 팔을 돌린다)
    static readonly float[,] ArmStroke =
    {
        // φ     DU     FB     FS    Sh
        { 0.00f,  0.95f, 0.35f, 0.95f, 0.15f },   // 머리 앞으로 쭉 뻗어 물에 들어간다
        { 0.15f,  0.55f, 0.85f, 0.75f, 0.05f },   // 물을 잡아 아래로
        { 0.30f,  0.00f, 0.95f, 0.45f, 0.00f },   // 배 아래로 당긴다 (팔꿈치 굽힘)
        { 0.45f, -0.45f, 0.40f, 0.85f, 0.00f },   // 허벅지까지 밀어낸다
        { 0.60f, -0.20f,-0.30f, 0.15f, 0.25f },   // 팔꿈치부터 물 밖으로
        { 0.80f,  0.50f,-0.15f, 0.20f, 0.35f },   // 팔꿈치 높이 들고 앞으로 돌린다
        { 1.00f,  0.95f, 0.35f, 0.95f, 0.15f },
    };

    static void CrawlPose(float phase, Dictionary<string, float> m)
    {
        Arm(m, "Left", phase);
        Arm(m, "Right", phase + 0.5f);

        float tw = Mathf.Sin(phase * Mathf.PI * 2f);
        m["Spine Twist Left-Right"] = 0.18f * tw;           // 팔 젓는 쪽으로 몸통이 굴러간다
        m["Chest Twist Left-Right"] = 0.14f * tw;
        m["Spine Front-Back"] = -0.15f;                      // 등을 살짝 젖혀 물 위로 머리를 든다
        m["Neck Nod Down-Up"] = 0.6f;
        m["Head Nod Down-Up"] = 0.5f;
        m["Head Turn Left-Right"] = -0.12f * tw;

        // 발차기: 한 주기에 양발 두 번씩, 무릎은 살짝만
        float k = phase * Mathf.PI * 2f * 2f;
        Leg(m, "Left", 0.38f + 0.20f * Mathf.Sin(k), 0.88f + 0.10f * Mathf.Sin(k + 1.2f));
        Leg(m, "Right", 0.38f - 0.20f * Mathf.Sin(k), 0.88f - 0.10f * Mathf.Sin(k + 1.2f));
        m["Left Foot Up-Down"] = -0.6f;                      // 발끝을 편다
        m["Right Foot Up-Down"] = -0.6f;
    }

    static void TreadPose(float phase, Dictionary<string, float> m)
    {
        float s = Mathf.Sin(phase * Mathf.PI * 2f);
        float c = Mathf.Cos(phase * Mathf.PI * 2f);
        foreach (string side in new[] { "Left", "Right" })
        {
            // 팔을 옆으로 벌리고 물을 앞뒤로 휘젓는다 (손목을 돌리며)
            m[side + " Arm Down-Up"] = -0.02f + 0.08f * s;
            m[side + " Arm Front-Back"] = 0.55f + 0.30f * s;
            m[side + " Arm Twist In-Out"] = 0.35f * c;
            m[side + " Forearm Stretch"] = 0.55f + 0.15f * c;
            m[side + " Hand Down-Up"] = 0.3f * c;
        }
        m["Spine Front-Back"] = 0.05f;
        m["Head Nod Down-Up"] = 0.08f + 0.04f * s;

        // 다리: 자전거 페달처럼 번갈아
        Leg(m, "Left", 0.62f + 0.22f * s, 0.45f + 0.30f * c);
        Leg(m, "Right", 0.62f - 0.22f * s, 0.45f - 0.30f * c);
    }

    static void Arm(Dictionary<string, float> m, string side, float phase)
    {
        phase -= Mathf.Floor(phase);
        int n = ArmStroke.GetLength(0);
        int i = 0;
        while (i < n - 2 && phase > ArmStroke[i + 1, 0]) i++;
        // Catmull-Rom (고리 모양으로 이어진 점들)
        int i0 = i == 0 ? n - 2 : i - 1, i1 = i, i2 = i + 1, i3 = i + 2 >= n ? 1 : i + 2;
        float t = Mathf.InverseLerp(ArmStroke[i1, 0], ArmStroke[i2, 0], phase);
        float Get(int col) => CatmullRom(ArmStroke[i0, col], ArmStroke[i1, col], ArmStroke[i2, col], ArmStroke[i3, col], t);
        m[side + " Arm Down-Up"] = Get(1);
        m[side + " Arm Front-Back"] = Get(2);
        m[side + " Forearm Stretch"] = Get(3);
        m[side + " Shoulder Down-Up"] = Get(4);
    }

    static void Leg(Dictionary<string, float> m, string side, float upper, float lower)
    {
        m[side + " Upper Leg Front-Back"] = upper;
        m[side + " Lower Leg Stretch"] = lower;
    }

    static float CatmullRom(float p0, float p1, float p2, float p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * (2f * p1 + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    // ------------------------------------------------------------------ 클립

    static AnimationClip MakeClip(string path, Dictionary<string, float> basePose, float period, Action<float, Dictionary<string, float>> pose)
    {
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null)
        {
            clip = new AnimationClip();
            AssetDatabase.CreateAsset(clip, path);
        }
        clip.ClearCurves();
        clip.frameRate = Fps;

        int frames = Mathf.RoundToInt(period * Fps);
        var samples = new List<Dictionary<string, float>>();
        var animated = new HashSet<string>();
        for (int f = 0; f <= frames; f++)
        {
            var m = new Dictionary<string, float>();
            pose(f / (float)frames, m);
            foreach (string k in m.Keys) animated.Add(k);
            samples.Add(m);
        }

        var names = new HashSet<string>(basePose.Keys);
        names.UnionWith(animated);
        foreach (string name in names)
        {
            var curve = new AnimationCurve();
            if (animated.Contains(name))
            {
                for (int f = 0; f <= frames; f++) curve.AddKey(new Keyframe(f / Fps, samples[f][name]));
                for (int k = 0; k < curve.length; k++)
                {
                    AnimationUtility.SetKeyLeftTangentMode(curve, k, AnimationUtility.TangentMode.ClampedAuto);
                    AnimationUtility.SetKeyRightTangentMode(curve, k, AnimationUtility.TangentMode.ClampedAuto);
                }
            }
            else
            {
                float v = basePose[name];
                curve.AddKey(0f, v);
                curve.AddKey(frames / Fps, v);
            }
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), name), curve);
        }

        var settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = true;
        settings.loopBlend = false;
        settings.loopBlendOrientation = true;
        settings.loopBlendPositionY = true;
        settings.loopBlendPositionXZ = true;
        settings.keepOriginalOrientation = true;
        settings.keepOriginalPositionY = true;
        settings.keepOriginalPositionXZ = true;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        EditorUtility.SetDirty(clip);
        return clip;
    }

    // ------------------------------------------------------------------ 애니메이터 상태

    static void AddStates(StringBuilder sb, AnimationClip crawl, AnimationClip tread)
    {
        var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (ctrl == null) { sb.AppendLine("컨트롤러 없음"); return; }
        AnimatorStateMachine sm = ctrl.layers[0].stateMachine;

        AnimatorState idleState = null;
        foreach (ChildAnimatorState s in sm.states) if (s.state.name == "Idle") idleState = s.state;
        bool writeDefaults = idleState == null || idleState.writeDefaultValues;

        AnimatorState swim = FindOrAdd(sm, "Swim", new Vector3(600, 420, 0));
        swim.motion = crawl;
        swim.speedParameter = "RunAnimMul";   // 헤엄 속도에 맞춰 팔 젓는 빠르기 (NetworkPlayerMovement가 정한다)
        swim.speedParameterActive = true;
        swim.writeDefaultValues = writeDefaults;

        AnimatorState swimIdle = FindOrAdd(sm, "SwimIdle", new Vector3(600, 500, 0));
        swimIdle.motion = tread;
        swimIdle.speedParameterActive = false;
        swimIdle.writeDefaultValues = writeDefaults;

        EditorUtility.SetDirty(ctrl);
        sb.AppendLine("states: Swim, SwimIdle (writeDefaults=" + writeDefaults + ")");

        foreach (AnimatorStateTransition t in sm.anyStateTransitions)
        {
            var conds = new List<string>();
            foreach (AnimatorCondition c in t.conditions) conds.Add(c.parameter + " " + c.mode + " " + c.threshold);
            sb.AppendLine("  any -> " + (t.destinationState != null ? t.destinationState.name : "?") + " [" + string.Join(", ", conds) + "]");
        }
    }

    static AnimatorState FindOrAdd(AnimatorStateMachine sm, string name, Vector3 pos)
    {
        foreach (ChildAnimatorState s in sm.states) if (s.state.name == name) return s.state;
        return sm.AddState(name, pos);
    }

    // ------------------------------------------------------------------ 물보라 묶음

    static void MakeFx(StringBuilder sb)
    {
        if (!AssetDatabase.IsValidFolder("Assets/Resources/Water")) AssetDatabase.CreateFolder("Assets/Resources", "Water");
        var fx = AssetDatabase.LoadAssetAtPath<LastTruck.SwimFx>(FxPath);
        if (fx == null)
        {
            fx = ScriptableObject.CreateInstance<LastTruck.SwimFx>();
            AssetDatabase.CreateAsset(fx, FxPath);
        }
        fx.splash = AssetDatabase.LoadAssetAtPath<GameObject>(ParticleFolder + "WaterSplash_Impact.prefab");
        fx.rippleTrail = AssetDatabase.LoadAssetAtPath<GameObject>(ParticleFolder + "WaterRipples_Trail.prefab");
        fx.rippleIdle = AssetDatabase.LoadAssetAtPath<GameObject>(ParticleFolder + "WaterRipples_Stationairy.prefab");
        EditorUtility.SetDirty(fx);
        sb.AppendLine("fx: splash=" + (fx.splash != null) + " trail=" + (fx.rippleTrail != null) + " idle=" + (fx.rippleIdle != null));
    }
}
