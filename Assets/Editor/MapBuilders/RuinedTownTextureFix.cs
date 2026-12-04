using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 폐허 마을(Top Down Post-Apocalyptic Pack) 스타일 텍스처를 고해상도로 다시 만든다.
///
/// 예전 Assets/LastTruck/Maps/Materials/TD_*_Stylized.png 는 원본(2048)을 256×256으로 줄이면서 색을 바꿔 만들어서
/// 큰 건물(가로 40m)에 입히면 흐릿하고 뭉개져 보였다.
/// 여기서는 그 256 그림의 "색 느낌"을 원본과 비교해 채널별 색 변환표(히스토그램 맞추기)로 배우고,
/// 원본을 1024로 줄인 그림에 같은 변환을 입혀 덮어쓴다 → 같은 색감, 4배 선명.
/// </summary>
public static class RuinedTownTextureFix
{
    private const string StylizedDir = "Assets/LastTruck/Maps/Materials";
    private const string PackDir = "Assets/Top_Down_Post-Apocalyptic_Pack";
    private const int OutSize = 1024;

    [MenuItem("Tools/Last Truck/Ending: Rebuild Ruined Town Textures (1024)")]
    private static void Menu() { Debug.Log(Run()); }

    public static string Run()
    {
        var sb = new StringBuilder();
        var packMats = AssetDatabase.FindAssets("t:Material", new[] { PackDir })
            .Select(g => AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g)))
            .Where(m => m != null).ToArray();

        foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { StylizedDir }))
        {
            string matPath = AssetDatabase.GUIDToAssetPath(guid);
            var sty = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (sty == null || !sty.name.EndsWith("_Stylized")) continue;
            var styTex = sty.mainTexture as Texture2D;
            if (styTex == null) { sb.AppendLine("텍스처 없음: " + sty.name); continue; }
            string styPath = AssetDatabase.GetAssetPath(styTex);

            string baseName = sty.name.Substring(0, sty.name.Length - "_Stylized".Length);
            Material orig = packMats.FirstOrDefault(m => m.name == baseName) ?? packMats.FirstOrDefault(m => m.name.StartsWith(baseName));
            Texture origTex = orig != null ? (orig.HasProperty("_BaseMap") ? orig.GetTexture("_BaseMap") : orig.mainTexture) : null;
            if (origTex == null) { sb.AppendLine("원본 못 찾음: " + sty.name); continue; }

            // 1) 색 변환표 배우기: 원본을 스타일 그림과 같은 크기로 줄여 픽셀끼리 비교
            int sw = styTex.width, sh = styTex.height;
            Color32[] small = ReadScaled(origTex, sw, sh);
            Color32[] target = ReadScaled(styTex, sw, sh);
            byte[][] lut = new byte[3][];
            for (int ch = 0; ch < 3; ch++) lut[ch] = MatchHistogram(small, target, ch);

            // 2) 원본을 1024로 줄이고 같은 변환을 입힌다
            Color32[] big = ReadScaled(origTex, OutSize, OutSize);
            for (int i = 0; i < big.Length; i++)
            {
                Color32 c = big[i];
                big[i] = new Color32(lut[0][c.r], lut[1][c.g], lut[2][c.b], 255);
            }
            var outTex = new Texture2D(OutSize, OutSize, TextureFormat.RGBA32, false);
            outTex.SetPixels32(big);
            outTex.Apply();
            File.WriteAllBytes(styPath, outTex.EncodeToPNG());
            Object.DestroyImmediate(outTex);

            AssetDatabase.ImportAsset(styPath, ImportAssetOptions.ForceUpdate);
            var imp = (TextureImporter)AssetImporter.GetAtPath(styPath);
            if (imp != null && imp.maxTextureSize < OutSize) { imp.maxTextureSize = OutSize; imp.SaveAndReimport(); }
            sb.AppendLine(sty.name + ": " + sw + " → " + OutSize + " (원본 " + orig.name + " " + origTex.width + ")");
        }
        AssetDatabase.Refresh();
        return sb.ToString();
    }

    /// <summary>텍스처를 w×h로 줄여 읽는다 (읽기 설정과 상관없이 GPU로 복사).</summary>
    private static Color32[] ReadScaled(Texture tex, int w, int h)
    {
        var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Graphics.Blit(tex, rt);
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
        t.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        t.Apply();
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);
        Color32[] px = t.GetPixels32();
        Object.DestroyImmediate(t);
        return px;
    }

    /// <summary>채널 ch의 값 분포를 src → dst 로 맞추는 변환표 (누적 분포를 같은 비율끼리 잇는다).</summary>
    private static byte[] MatchHistogram(Color32[] src, Color32[] dst, int ch)
    {
        double[] cs = Cdf(src, ch), cd = Cdf(dst, ch);
        var lut = new byte[256];
        int j = 0;
        for (int i = 0; i < 256; i++)
        {
            while (j < 255 && cd[j] < cs[i]) j++;
            lut[i] = (byte)j;
        }
        return lut;
    }

    private static double[] Cdf(Color32[] px, int ch)
    {
        var hist = new double[256];
        foreach (Color32 c in px) hist[ch == 0 ? c.r : ch == 1 ? c.g : c.b]++;
        double sum = 0;
        for (int i = 0; i < 256; i++) { sum += hist[i]; hist[i] = sum / px.Length; }
        return hist;
    }
}
