using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 지도(M) 바탕 그림 굽기: 위에서 내려다본 맵 전체를 직교 카메라로 찍어 Resources/UI/WorldMap/WorldMap.png로 저장한다.
/// 찍는 범위는 런타임 LastTruck.WorldMapData.Min/Max와 같다 (바꾸면 둘 다 바꾼다).
/// 갈 수 없는 곳(절벽, 바다, 맵 밖)은 검게 칠해서 탐사할 수 있는 장소의 윤곽만 남긴다 (WorldMapPlayableArea).
/// MiningMapTest 씬을 연 상태에서 굽는다. 맵을 고친 뒤 메뉴 Tools/Last Truck/Map: Bake World Map Image를 다시 실행하면 지도 그림이 새로 나온다.
/// </summary>
public static class WorldMapBaker
{
    const string OutDir = "Assets/Resources/UI/WorldMap";
    const string OutPath = OutDir + "/WorldMap.png";
    const string MaskPath = OutDir + "/WorldMapMask.png";   // 갈 수 있는 곳 = 불투명 (미니맵에서 그곳만 밝게 할 때 쓴다)
    const string SceneName = "MiningMapTest";
    const int Width = 2048;
    const float CamHeight = 700f;
    const float CaveCutHeight = -0.5f;   // 동굴은 이 높이 위(절벽, 땅)를 잘라 내고 찍어서 내부가 보이게 한다

    [MenuItem("Tools/Last Truck/Map: Bake World Map Image")]
    public static void Bake()
    {
        string msg = BakeNow();
        Debug.Log("[WorldMapBaker] " + msg);
    }

    public static string BakeNow()
    {
        Vector2 min = LastTruck.WorldMapData.Min, max = LastTruck.WorldMapData.Max;
        float w = max.x - min.x, h = max.y - min.y;
        int height = Mathf.RoundToInt(Width * h / w);

        UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetSceneByName(SceneName);
        if (!scene.isLoaded) return SceneName + " 씬을 먼저 열어 주세요.";
        float[] playable = WorldMapPlayableArea.Build(Width, height, min, max, out bool[] cave);
        if (playable == null) return "내비메시가 없어 갈 수 있는 곳을 찾지 못했습니다.";

        // 다른 씬과 같이 열려 있어도 맵 씬의 조명으로 찍는다
        UnityEngine.SceneManagement.Scene active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (active != scene) UnityEngine.SceneManagement.SceneManager.SetActiveScene(scene);

        // 찍는 동안만: 안개 끄기, 파티클/선(안개 연기, 조준선 등) 숨기기
        bool fog = RenderSettings.fog;
        RenderSettings.fog = false;
        var hidden = new System.Collections.Generic.List<Renderer>();
        foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
        {
            if (!r.enabled) continue;
            if (r.gameObject.scene != scene || r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer) { r.enabled = false; hidden.Add(r); }
        }

        var go = new GameObject("WorldMapBakeCamera") { hideFlags = HideFlags.HideAndDontSave };
        var cam = go.AddComponent<Camera>();
        cam.orthographic = true;
        cam.orthographicSize = h * 0.5f;
        cam.aspect = w / h;
        cam.transform.position = new Vector3((min.x + max.x) * 0.5f, CamHeight, (min.y + max.y) * 0.5f);
        cam.transform.rotation = Quaternion.Euler(90f, 0f, 0f);   // 화면 위쪽 = 북쪽(+Z)
        cam.nearClipPlane = 1f;
        cam.farClipPlane = 1200f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        cam.enabled = false;

        var rt = new RenderTexture(Width, height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        cam.targetTexture = rt;
        Texture2D tex = null;
        try
        {
            tex = new Texture2D(Width, height, TextureFormat.RGB24, false);
            Color[] px = Shoot(cam, rt, tex);
            cam.nearClipPlane = CamHeight - CaveCutHeight;
            Color[] caves = Shoot(cam, rt, tex);
            for (int i = 0; i < px.Length; i++)
            {
                if (cave[i] && caves[i].maxColorComponent < 0.02f) playable[i] = 0f;   // 동굴 벽 속 (빈 곳)
                px[i] = (cave[i] ? caves[i] : px[i]) * playable[i];
            }
            tex.SetPixels(px);
            tex.Apply();

            Directory.CreateDirectory(OutDir);
            File.WriteAllBytes(OutPath, tex.EncodeToPNG());
            WriteMask(playable, height);
        }
        finally
        {
            cam.targetTexture = null;
            rt.Release();
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(go);
            if (tex != null) Object.DestroyImmediate(tex);
            foreach (Renderer r in hidden) if (r != null) r.enabled = true;
            RenderSettings.fog = fog;
            if (active.IsValid() && active != scene) UnityEngine.SceneManagement.SceneManager.SetActiveScene(active);
        }

        Import(OutPath, 2048);
        Import(MaskPath, 1024);
        return "saved " + OutPath + " (" + Width + "x" + height + ", " + (w / Width).ToString("F2") + " m/px)";
    }

    static Color[] Shoot(Camera cam, RenderTexture rt, Texture2D tex)
    {
        cam.Render();
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = rt;
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;
        Stylize(tex);
        return tex.GetPixels();
    }

    static void WriteMask(float[] playable, int height)
    {
        var mask = new Texture2D(Width, height, TextureFormat.RGBA32, false);
        var px = new Color32[playable.Length];
        for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(playable[i] * 255f));
        mask.SetPixels32(px);
        File.WriteAllBytes(MaskPath, mask.EncodeToPNG());
        Object.DestroyImmediate(mask);
    }

    static void Import(string path, int maxSize)
    {
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var imp = AssetImporter.GetAtPath(path) as TextureImporter;
        if (imp == null) return;
        imp.textureType = TextureImporterType.Default;
        imp.mipmapEnabled = true;
        imp.wrapMode = TextureWrapMode.Clamp;
        imp.maxTextureSize = maxSize;
        imp.textureCompression = TextureImporterCompression.CompressedHQ;
        imp.sRGBTexture = true;
        imp.SaveAndReimport();
    }

    /// <summary>지도답게: 살짝 밝게 + 채도 조금 올리기 (그림자 진 숲이 너무 어둡지 않게).</summary>
    static void Stylize(Texture2D tex)
    {
        Color[] px = tex.GetPixels();
        for (int i = 0; i < px.Length; i++)
        {
            Color c = px[i];
            float l = c.r * 0.299f + c.g * 0.587f + c.b * 0.114f;
            c = Color.LerpUnclamped(new Color(l, l, l), c, 1.18f);    // 채도
            c.r = Mathf.Pow(Mathf.Clamp01(c.r), 0.85f);                // 어두운 곳 들어올리기
            c.g = Mathf.Pow(Mathf.Clamp01(c.g), 0.85f);
            c.b = Mathf.Pow(Mathf.Clamp01(c.b), 0.85f);
            c.a = 1f;
            px[i] = c;
        }
        tex.SetPixels(px);
        tex.Apply();
    }
}
