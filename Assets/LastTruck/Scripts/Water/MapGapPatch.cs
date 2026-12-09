using UnityEngine;
using UnityEngine.SceneManagement;

namespace LastTruck
{
    /// <summary>
    /// 원래 지도와 북쪽 확장 초원(EXP_Tile_Meadow) 사이에 땅 타일이 빠진 두 곳을 메운다.
    /// 그 자리에는 바닥 없이 강물 판만 떠 있어서 네모난 파란 물이나 하늘이 비쳐 보였다.
    /// 씬 파일(100MB 제한에 가깝다)을 건드리지 않으려고, 옆 타일을 납작하게 눌러 게임이 켜질 때 깐다.
    /// </summary>
    public static class MapGapPatch
    {
        private const string SceneName = "MiningMapTest";
        private const float TopY = 0.995f;      // 주변 타일 가장자리 높이(1.0)와 거의 같고 물(0.9)보다 높다
        private const float Flatness = 0.02f;

        private struct Patch
        {
            public string Source;      // 본뜰 옆 타일
            public Rect Area;          // 메울 곳 (월드 x, z, 너비, 깊이)
        }

        private static readonly Patch[] Patches =
        {
            new Patch { Source = "EXP_Tile_Meadow_6_20", Area = Rect.MinMaxRect(18f, 96f, 41f, 115.05f) },
            new Patch { Source = "EXP_Tile_Meadow_7_20", Area = Rect.MinMaxRect(41f, 96f, 64f, 115.05f) },
            new Patch { Source = "EXP_Tile_Meadow_2_20", Area = Rect.MinMaxRect(-76f, 90f, -50.95f, 115.05f) },
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            OnSceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name != SceneName || GameObject.Find("MapGapPatch") != null) return;
            var root = new GameObject("MapGapPatch");
            SceneManager.MoveGameObjectToScene(root, scene);
            foreach (Patch p in Patches) Build(root.transform, p);
        }

        private static void Build(Transform root, Patch p)
        {
            GameObject source = GameObject.Find(p.Source);
            // 타일은 정적 배칭으로 합쳐질 수 있으므로 원본 메시는 충돌체에서 가져온다
            MeshCollider mc = source != null ? source.GetComponent<MeshCollider>() : null;
            Renderer look = source != null ? source.GetComponent<Renderer>() : null;
            if (mc == null || mc.sharedMesh == null || look == null)
            {
                Debug.LogWarning("[MapGapPatch] 본뜰 타일이 없습니다: " + p.Source);
                return;
            }

            // 부모(메울 곳 크기로 늘임) → 자식(타일 원래 크기·방향, 가운데 정렬)
            Bounds b = mc.bounds;
            var holder = new GameObject("Patch_" + p.Source).transform;
            holder.SetParent(root, false);
            holder.position = new Vector3(p.Area.center.x, TopY, p.Area.center.y);
            holder.localScale = new Vector3(p.Area.width / b.size.x, Flatness, p.Area.height / b.size.z);

            var tile = new GameObject("Ground", typeof(MeshFilter), typeof(MeshRenderer));
            tile.transform.SetParent(holder, false);
            tile.transform.localPosition = source.transform.position - new Vector3(b.center.x, b.max.y, b.center.z);
            tile.transform.localRotation = source.transform.rotation;
            tile.transform.localScale = source.transform.lossyScale;
            tile.GetComponent<MeshFilter>().sharedMesh = mc.sharedMesh;
            var mr = tile.GetComponent<MeshRenderer>();
            mr.sharedMaterials = look.sharedMaterials;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            var ground = new GameObject("GroundCollider", typeof(BoxCollider));
            ground.transform.SetParent(root, false);
            ground.transform.position = new Vector3(p.Area.center.x, TopY - 1f, p.Area.center.y);
            ground.GetComponent<BoxCollider>().size = new Vector3(p.Area.width, 2f, p.Area.height);
            ground.layer = source.layer;
        }
    }
}
