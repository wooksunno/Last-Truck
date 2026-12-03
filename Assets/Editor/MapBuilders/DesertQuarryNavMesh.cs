using UnityEditor;
using UnityEngine;

/// <summary>
/// 사막 + 채석장 바닥에만 좀비 길(내비메시)을 따로 굽는다 (Map 전체를 다시 구우면 Unity가 크래시했다).
///  - 범위(Volume): x -640~600, z 590~1065, y -58~115. 채석장 지하 광산 바닥(y -60 아래)은 넣지 않는다.
///  - 숲 광산 초원 → 사막으로 올라오는 터널 출구(x -378~-333, z 약 590)에 NavMeshLink를 놓아 기존 길과 잇는다.
///  - 채석장 구덩이 경사로마다 끊긴 구간에 짧은 NavMeshLink를 깔아 층끼리 잇는다 (BuildRampLinks).
/// 메뉴: Tools/Last Truck/Map: Bake Desert+Quarry NavMesh. 굽기 전에 씬을 저장한다.
/// </summary>
public static class DesertQuarryNavMesh
{
    const string RootName = "DesertQuarryNav";
    const string AssetDir = "Assets/Scenes/MiningMapAssets/DesertQuarry";
    const string AssetPath = AssetDir + "/NavMesh-DesertQuarry.asset";

    static readonly Vector3 VolumeMin = new Vector3(-640f, -58f, 590f);   // 채석장 구덩이 맨 아래가 y -53까지 내려간다
    static readonly Vector3 VolumeMax = new Vector3(600f, 115f, 1065f);

    public static string LastResult;

    [MenuItem("Tools/Last Truck/Map: Bake Desert+Quarry NavMesh")]
    static void Menu() { Debug.Log("[DesertQuarryNavMesh] " + Bake()); }

    public static string Bake()
    {
        var map = GameObject.Find("Map");
        if (map == null) return LastResult = "Map이 없어요";
        var mapSurface = map.GetComponent<Unity.AI.Navigation.NavMeshSurface>();

        Transform root = map.transform.Find(RootName);
        if (root == null)
        {
            root = new GameObject(RootName).transform;
            root.SetParent(map.transform, false);
        }
        root.position = Vector3.zero;
        root.rotation = Quaternion.identity;

        var surface = root.GetComponent<Unity.AI.Navigation.NavMeshSurface>();
        if (surface == null) surface = root.gameObject.AddComponent<Unity.AI.Navigation.NavMeshSurface>();
        surface.collectObjects = Unity.AI.Navigation.CollectObjects.Volume;
        surface.center = (VolumeMin + VolumeMax) * 0.5f;
        surface.size = VolumeMax - VolumeMin;
        surface.useGeometry = UnityEngine.AI.NavMeshCollectGeometry.PhysicsColliders;
        if (mapSurface != null)
        {
            surface.agentTypeID = mapSurface.agentTypeID;
            surface.layerMask = mapSurface.layerMask;
            surface.overrideVoxelSize = mapSurface.overrideVoxelSize;
            surface.voxelSize = mapSurface.voxelSize;
            surface.overrideTileSize = mapSurface.overrideTileSize;
            surface.tileSize = mapSurface.tileSize;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        surface.BuildNavMesh();
        if (surface.navMeshData == null) return LastResult = "bake failed";

        System.IO.Directory.CreateDirectory(AssetDir);
        if (AssetDatabase.LoadAssetAtPath<Object>(AssetPath) != null) AssetDatabase.DeleteAsset(AssetPath);
        AssetDatabase.CreateAsset(surface.navMeshData, AssetPath);
        EditorUtility.SetDirty(surface);

        // 터널 출구: 숲 광산 쪽 기존 길(z 582) ↔ 사막 바닥(z 602)
        Transform links = root.Find("NavLinks");
        if (links != null) Object.DestroyImmediate(links.gameObject);
        links = new GameObject("NavLinks").transform;
        links.SetParent(root, false);
        float yOld = GroundY(new Vector3(-356f, 0f, 582f));
        float yNew = GroundY(new Vector3(-356f, 0f, 602f));
        var go = new GameObject("Link_ForestMineToDesert");
        go.transform.SetParent(links, false);
        go.transform.position = new Vector3(-356f, (yOld + yNew) * 0.5f, 592f);
        var link = go.AddComponent<Unity.AI.Navigation.NavMeshLink>();
        link.agentTypeID = surface.agentTypeID;
        link.startPoint = new Vector3(0f, yOld - go.transform.position.y, -10f);
        link.endPoint = new Vector3(0f, yNew - go.transform.position.y, 10f);
        link.width = 40f;
        link.bidirectional = true;
        link.UpdateLink();

        string ramps = BuildRampLinks(links, surface.agentTypeID);

        AssetDatabase.SaveAssets();
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        var b = surface.navMeshData.sourceBounds;
        return LastResult = "desert+quarry navmesh baked in " + (sw.ElapsedMilliseconds / 1000f).ToString("F1") + "s: "
                            + b.min.ToString("F0") + ".." + b.max.ToString("F0") + ", link y " + yOld.ToString("F1") + "→" + yNew.ToString("F1")
                            + ", " + ramps;
    }

    [MenuItem("Tools/Last Truck/Map: Rebuild Quarry Ramp Links")]
    static void RampMenu()
    {
        var map = GameObject.Find("Map");
        Transform links = map != null ? map.transform.Find(RootName + "/NavLinks") : null;
        if (links == null) { Debug.LogWarning("[DesertQuarryNavMesh] 먼저 Bake Desert+Quarry NavMesh를 실행하세요"); return; }
        var surface = links.parent.GetComponent<Unity.AI.Navigation.NavMeshSurface>();
        Debug.Log("[DesertQuarryNavMesh] " + BuildRampLinks(links, surface != null ? surface.agentTypeID : 0));
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
    }

    /// <summary>
    /// 채석장 구덩이의 나무 경사로(Map/09_Quarry/Ramps/Ramp_*)는 판자 두 장이 겹치는 이음매에 턱이 있어서
    /// 내비메시가 경사로 중간에서 끊긴다. 경사로마다 "윗층 바닥 → 아래층 바닥"을 잇는 NavMeshLink를 깐다.
    /// 경사로가 직선이라 좀비는 링크를 따라 경사로 위를 그대로 걸어 내려가고 올라온다.
    /// </summary>
    public static string BuildRampLinks(Transform links, int agentTypeID)
    {
        var rampsRoot = GameObject.Find("Map/09_Quarry/Ramps");
        if (rampsRoot == null) return "ramps: 없음";
        for (int i = links.childCount - 1; i >= 0; i--)
            if (links.GetChild(i).name.StartsWith("Link_Ramp_")) Object.DestroyImmediate(links.GetChild(i).gameObject);

        int made = 0;
        var fails = new System.Collections.Generic.List<string>();
        foreach (Transform ramp in rampsRoot.transform)
        {
            // 판자(가장 넓은 콜라이더 두 개)만 본다. 나머지는 난간·받침대
            var cols = ramp.GetComponentsInChildren<Collider>();
            System.Array.Sort(cols, (a, c) => (c.bounds.size.x * c.bounds.size.z).CompareTo(a.bounds.size.x * a.bounds.size.z));
            if (cols.Length < 2) { fails.Add(ramp.name + "(판자 없음)"); continue; }
            Bounds hi = cols[0].bounds, lo = cols[1].bounds;
            if (lo.center.y > hi.center.y) { var t = hi; hi = lo; lo = t; }
            Bounds all = hi; all.Encapsulate(lo);

            // 내려가는 방향 = 높은 판자 → 낮은 판자 (x 또는 z 한 축)
            Vector3 d = lo.center - hi.center; d.y = 0f;
            bool alongX = Mathf.Abs(d.x) > Mathf.Abs(d.z);
            Vector3 dir = alongX ? new Vector3(Mathf.Sign(d.x), 0f, 0f) : new Vector3(0f, 0f, Mathf.Sign(d.z));
            float lateral = alongX ? all.center.z : all.center.x;
            float width = alongX ? all.size.z : all.size.x;
            float hiEnd = alongX ? (dir.x > 0 ? all.min.x : all.max.x) : (dir.z > 0 ? all.min.z : all.max.z);
            float loEnd = alongX ? (dir.x > 0 ? all.max.x : all.min.x) : (dir.z > 0 ? all.max.z : all.min.z);

            Vector3 top, bottom;
            if (!LandingPoint(alongX, hiEnd, -dir, lateral, all.max.y + 3f, ramp, out top) ||
                !LandingPoint(alongX, loEnd, dir, lateral, lo.max.y + 3f, ramp, out bottom))
            { fails.Add(ramp.name + "(바닥 못 찾음)"); continue; }

            // 윗층 → 판자 위 3m 간격 점들 → 아래층. 내비메시로 이미 이어진 구간은 그대로 두고,
            // 끊긴 구간(판자 이음매 턱 등)만 짧은 링크로 잇는다 — 긴 링크 하나로 이으면 직선으로 가로질러 판자 위로 1m씩 뜬다.
            var pts = new System.Collections.Generic.List<Vector3> { top };
            float len = Mathf.Abs(loEnd - hiEnd);
            for (float s = 1.5f; s < len - 1f; s += 3f)
            {
                float a = hiEnd + (alongX ? dir.x : dir.z) * s;
                Vector3 o = alongX ? new Vector3(a, all.max.y + 3f, lateral) : new Vector3(lateral, all.max.y + 3f, a);
                Vector3 deck;
                if (DeckPoint(o, ramp, out deck)) pts.Add(deck);
            }
            pts.Add(bottom);

            int k = 0;
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                if (Connected(pts[i], pts[i + 1])) continue;
                var go = new GameObject("Link_" + ramp.name + "_" + (k++));
                go.transform.SetParent(links, false);
                go.transform.position = (pts[i] + pts[i + 1]) * 0.5f;
                var link = go.AddComponent<Unity.AI.Navigation.NavMeshLink>();
                link.agentTypeID = agentTypeID;
                link.startPoint = pts[i] - go.transform.position;
                link.endPoint = pts[i + 1] - go.transform.position;
                link.width = Mathf.Max(1.5f, width - 2f);
                link.bidirectional = true;
                link.UpdateLink();
                made++;
            }
            if (!Connected(top, bottom)) fails.Add(ramp.name + "(이어지지 않음)");
        }
        return "ramp links " + made + (fails.Count > 0 ? " (실패: " + string.Join(", ", fails.ToArray()) + ")" : "");
    }

    // 판자 윗면 위의 내비메시 점
    static bool DeckPoint(Vector3 from, Transform ramp, out Vector3 p)
    {
        p = Vector3.zero;
        var hits = Physics.RaycastAll(from, Vector3.down, 30f, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (x, y) => x.distance.CompareTo(y.distance));
        foreach (var h in hits)
        {
            if (!h.collider.transform.IsChildOf(ramp) || h.normal.y < 0.6f) continue;
            UnityEngine.AI.NavMeshHit nh;
            if (UnityEngine.AI.NavMesh.SamplePosition(h.point, out nh, 0.8f, UnityEngine.AI.NavMesh.AllAreas)
                && Mathf.Abs(nh.position.y - h.point.y) < 0.6f)
            {
                p = nh.position;
                return true;
            }
            return false;
        }
        return false;
    }

    // 두 점이 내비메시로 (돌아가지 않고) 바로 이어지는지
    static bool Connected(Vector3 a, Vector3 b)
    {
        var path = new UnityEngine.AI.NavMeshPath();
        if (!UnityEngine.AI.NavMesh.CalculatePath(a, b, UnityEngine.AI.NavMesh.AllAreas, path)) return false;
        if (path.status != UnityEngine.AI.NavMeshPathStatus.PathComplete) return false;
        float l = 0f;
        for (int i = 1; i < path.corners.Length; i++) l += Vector3.Distance(path.corners[i - 1], path.corners[i]);
        return l < Vector3.Distance(a, b) * 1.5f + 2f;
    }

    // 경사로 끝에서 바깥쪽 층 바닥 위 내비메시 점. 층 턱이 좁은 곳이 있어서(끝에서 2m 뒤가 다음 낭떠러지)
    // 판자 끝 높이와 2m 안쪽으로 차이 나는 바닥만 받는다 — 아니면 한 층 더 아래로 떨어진 점을 잡는다.
    static bool LandingPoint(bool alongX, float endCoord, Vector3 outward, float lateral, float fromY, Transform ramp, out Vector3 p)
    {
        p = Vector3.zero;
        float sign = alongX ? outward.x : outward.z;
        System.Func<float, Vector3> at = s =>
        {
            float a = endCoord + sign * s;
            return alongX ? new Vector3(a, fromY, lateral) : new Vector3(lateral, fromY, a);
        };

        // 판자 끝 높이: 끝에서 안쪽으로 들어가며 처음 맞는 판자
        float deckY = float.NaN;
        for (float s = 0f; s >= -6f && float.IsNaN(deckY); s -= 0.5f)
            foreach (var h in Physics.RaycastAll(at(s), Vector3.down, 30f, ~0, QueryTriggerInteraction.Ignore))
                if (h.collider.transform.IsChildOf(ramp) && h.normal.y > 0.8f && (float.IsNaN(deckY) || h.point.y > deckY)) deckY = h.point.y;
        if (float.IsNaN(deckY)) return false;

        for (int pass = 0; pass < 2; pass++)
        {
            float s0 = pass == 0 ? 1f : 0.5f, s1 = pass == 0 ? 8f : -3f, ds = pass == 0 ? 0.75f : -0.5f;
            for (float s = s0; pass == 0 ? s <= s1 : s >= s1; s += ds)
            {
                var hits = Physics.RaycastAll(at(s), Vector3.down, 30f, ~0, QueryTriggerInteraction.Ignore);
                System.Array.Sort(hits, (x, y) => x.distance.CompareTo(y.distance));
                foreach (var h in hits)
                {
                    if (h.collider.transform.IsChildOf(ramp)) continue;
                    if (h.normal.y < 0.8f || Mathf.Abs(h.point.y - deckY) > 2f) break;
                    UnityEngine.AI.NavMeshHit nh;
                    if (UnityEngine.AI.NavMesh.SamplePosition(h.point, out nh, 1.5f, UnityEngine.AI.NavMesh.AllAreas)
                        && Mathf.Abs(nh.position.y - h.point.y) < 1f)
                    {
                        p = nh.position;
                        return true;
                    }
                    break;
                }
            }
        }
        return false;
    }

    static float GroundY(Vector3 xz)
    {
        return Physics.Raycast(new Vector3(xz.x, 300f, xz.z), Vector3.down, out RaycastHit h, 600f, ~0, QueryTriggerInteraction.Ignore)
            ? h.point.y : 0f;
    }
}
