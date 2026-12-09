using System.Collections.Generic;
using CraftingSystem;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// 지도에서 "실제로 갈 수 있는 곳"을 찾는다 (WorldMapBaker가 나머지를 검게 칠할 때 쓴다).
///  - 걸을 수 있는 길(내비메시) 중 지역 이름/시작 지점/내비메시 링크와 이어진 땅만 쓴다. 절벽 꼭대기나 맵 밖 조각은 빠진다.
///  - 동굴 통로처럼 길 데이터가 끊긴 곳은 그 안에 놓인 자원 둘레와, 가까운 자원끼리 이은 길로 채운다.
///  - 절벽 밑으로 파고든 가장자리는 지도에 절벽만 보이므로 뺀다.
/// </summary>
public static class WorldMapPlayableArea
{
    const float NodeRadius = 10f;         // 동굴 자원 둘레 (m)
    const float NodeLink = 40f;           // 이 안의 동굴 자원끼리는 이어진 통로로 본다 (m)
    const float CliffSize = 40f;          // 이보다 넓은 덩어리만 절벽으로 본다 (m)
    const float CoverHeight = 10f;        // 길보다 이만큼 위를 큰 지형이 덮고 있으면 절벽 밑
    const float CaveDepth = -3f;          // 이보다 낮은 길은 동굴 (덮여 있는 게 정상)
    const float MaxHole = 6000f;          // 이보다 작은 구멍(바위, 연못, 건물)은 메운다 (m²)
    const float Grow = 14f, Shrink = 12f; // 넓혔다 줄여서 바위·건물 때문에 파인 가장자리를 메운다. 차이만큼 넓어진다 (길은 벽에서 조금 떨어져 있다)
    const float Feather = 3f;             // 가장자리를 흐리는 폭 (m)

    // 지붕(잔디 언덕)으로 덮인 숲 광산: 위에서는 지붕만 보이지만 갈 수 있는 곳이다 (x, z 범위)
    static readonly Rect ForestMine = Rect.MinMaxRect(-480f, 170f, -230f, 600f);
    // 채석장 구덩이: 층마다 길이 조각나 있어서 범위 안의 길은 모두 쓴다
    static readonly Rect QuarryPit = Rect.MinMaxRect(-165f, 595f, 170f, 890f);
    // 폐허 도시로 건너가는 바다 다리 (도시 이름 자리는 건물 안이라 시작점으로 못 쓴다)
    static readonly Vector3 TownBridge = new Vector3(700f, 2f, 55f);

    /// <summary>
    /// 픽셀마다 0(못 가는 곳) ~ 1(갈 수 있는 곳). 왼쪽 아래부터 (Texture2D와 같은 순서).
    /// cave: 땅 위 길은 없고 동굴만 있는 픽셀 (위에서 보면 절벽에 가려진다).
    /// </summary>
    public static float[] Build(int w, int h, Vector2 min, Vector2 max, out bool[] cave)
    {
        cave = null;
        float pxPerM = w / (max.x - min.x);
        NavMeshTriangulation nav = NavMesh.CalculateTriangulation();
        if (nav.indices == null || nav.indices.Length == 0) return null;
        Physics.SyncTransforms();

        var ground = new bool[w * h];
        var under = new bool[w * h];
        var navY = new float[w * h];
        RasterizeNav(nav, ground, under, navY, w, h, min, pxPerM);
        RemoveUnderCliffs(ground, navY, w, h, min, pxPerM);
        StampCaveNodes(under, w, h, min, pxPerM);

        ground = Smooth(ground, w, h, pxPerM);
        under = Smooth(under, w, h, pxPerM);
        cave = new bool[w * h];
        float[] toGround = Distance(ground, w, h, true), toCave = Distance(under, w, h, true);
        var result = new float[w * h];
        for (int i = 0; i < result.Length; i++)
        {
            cave[i] = toCave[i] < toGround[i];   // 흐린 가장자리도 동굴 쪽이면 동굴 그림을 쓴다
            result[i] = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Min(toGround[i], toCave[i]) / (Feather * pxPerM));
        }
        return result;
    }

    static bool[] Smooth(bool[] mask, int w, int h, float pxPerM)
    {
        mask = Within(mask, w, h, Grow * pxPerM, true);
        mask = Within(mask, w, h, Shrink * pxPerM, false);
        FillHoles(mask, w, h, Mathf.RoundToInt(MaxHole * pxPerM * pxPerM));
        return mask;
    }

    // ---------------------------------------------------------------- 길 (내비메시)

    static void RasterizeNav(NavMeshTriangulation nav, bool[] ground, bool[] under, float[] navY, int w, int h, Vector2 min, float s)
    {
        Vector3[] v = nav.vertices;
        int[] idx = nav.indices;
        var parent = new int[v.Length];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        var same = new Dictionary<Vector3Int, int>();
        for (int i = 0; i < v.Length; i++)
        {
            var key = new Vector3Int(Mathf.RoundToInt(v[i].x * 5f), Mathf.RoundToInt(v[i].y * 2f), Mathf.RoundToInt(v[i].z * 5f));
            if (same.TryGetValue(key, out int j)) parent[Find(parent, i)] = Find(parent, j);
            else same[key] = i;
        }
        for (int i = 0; i < idx.Length; i += 3)
        {
            int a = Find(parent, idx[i]);
            parent[Find(parent, idx[i + 1])] = a;
            parent[Find(parent, idx[i + 2])] = a;
        }

        var keep = new HashSet<int>();
        foreach (Vector3 seed in Seeds())
        {
            if (!NavMesh.SamplePosition(seed, out NavMeshHit hit, 12f, NavMesh.AllAreas)) continue;
            for (int i = 0; i < idx.Length; i += 3)
            {
                Vector3 a = v[idx[i]], b = v[idx[i + 1]], c = v[idx[i + 2]];
                if (hit.position.y < Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - 1f || hit.position.y > Mathf.Max(a.y, Mathf.Max(b.y, c.y)) + 1f) continue;
                if (!Inside(hit.position.x, hit.position.z, a, b, c, 0.02f)) continue;
                keep.Add(Find(parent, idx[i]));
                break;
            }
        }

        for (int i = 0; i < idx.Length; i += 3)
        {
            Vector3 a = v[idx[i]], b = v[idx[i + 1]], c = v[idx[i + 2]];
            bool quarry = a.y < 10f && QuarryPit.Contains(new Vector2(a.x, a.z));
            if (!quarry && !keep.Contains(Find(parent, idx[i]))) continue;
            int x0 = Mathf.Clamp((int)((Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - min.x) * s), 0, w - 1);
            int x1 = Mathf.Clamp((int)((Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - min.x) * s), 0, w - 1);
            int z0 = Mathf.Clamp((int)((Mathf.Min(a.z, Mathf.Min(b.z, c.z)) - min.y) * s), 0, h - 1);
            int z1 = Mathf.Clamp((int)((Mathf.Max(a.z, Mathf.Max(b.z, c.z)) - min.y) * s), 0, h - 1);
            float y = (a.y + b.y + c.y) / 3f;
            bool isCave = y < CaveDepth && !quarry;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    if (!Inside(min.x + (x + 0.5f) / s, min.y + (z + 0.5f) / s, a, b, c, 0.02f)) continue;
                    int k = z * w + x;
                    if (isCave) { under[k] = true; continue; }
                    navY[k] = ground[k] ? Mathf.Min(navY[k], y) : y;
                    ground[k] = true;
                }
        }
    }

    static IEnumerable<Vector3> Seeds()
    {
        yield return TownBridge;
        foreach (var p in Object.FindObjectsByType<LastTruck.Networking.PlayerSpawnPoint>(FindObjectsSortMode.None)) yield return p.transform.position;
        foreach (NavMeshLink link in Object.FindObjectsByType<NavMeshLink>(FindObjectsSortMode.None))
        {
            yield return link.transform.TransformPoint(link.startPoint);
            yield return link.transform.TransformPoint(link.endPoint);
        }
        foreach (LastTruck.WorldMapData.Place p in LastTruck.WorldMapData.BigPlaces)
            yield return new Vector3(p.pos.x, 2f, p.pos.y);
    }

    static int Find(int[] parent, int a)
    {
        while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; }
        return a;
    }

    static bool Inside(float x, float z, Vector3 a, Vector3 b, Vector3 c, float eps)
    {
        float d = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
        if (Mathf.Abs(d) < 1e-6f) return false;
        float u = ((x - a.x) * (c.z - a.z) - (c.x - a.x) * (z - a.z)) / d;
        float t = ((b.x - a.x) * (z - a.z) - (x - a.x) * (b.z - a.z)) / d;
        return u >= -eps && t >= -eps && u + t <= 1f + eps;
    }

    // ---------------------------------------------------------------- 절벽 밑 빼기 / 자원 둘레 더하기

    static void RemoveUnderCliffs(bool[] mask, float[] navY, int w, int h, Vector2 min, float s)
    {
        for (int z = 0; z < h; z++)
            for (int x = 0; x < w; x++)
            {
                int k = z * w + x;
                if (!mask[k]) continue;
                var p = new Vector2(min.x + (x + 0.5f) / s, min.y + (z + 0.5f) / s);
                if (ForestMine.Contains(p)) continue;
                if (!Physics.Raycast(new Vector3(p.x, 600f, p.y), Vector3.down, out RaycastHit hit, 600f - navY[k] - CoverHeight, ~0, QueryTriggerInteraction.Ignore)) continue;
                Vector3 size = hit.collider.bounds.size;
                if (Mathf.Min(size.x, size.z) > CliffSize) mask[k] = false;   // 나무/건물이 아니라 큰 지형
            }
    }

    static void StampCaveNodes(bool[] mask, int w, int h, Vector2 min, float s)
    {
        var nodes = new List<Component>();
        nodes.AddRange(Object.FindObjectsByType<SpecialResourceNode>(FindObjectsSortMode.None));
        nodes.AddRange(Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None));
        nodes.AddRange(Object.FindObjectsByType<TreasureChest>(FindObjectsSortMode.None));
        var points = new List<Vector3>();
        foreach (Component n in nodes)
            if (n.transform.position.y < 0f) points.Add(n.transform.position);   // 땅 위 자원은 길 데이터로 충분하다 (동굴만 보충)

        foreach (Vector3 p in points)
        {
            var near = points.FindAll(o => (o - p).sqrMagnitude < NodeLink * NodeLink);
            if (near.Count < 4) continue;   // 맵 밖에 혼자 남은 자원 (자기 자신 포함 4개 미만)
            Stamp(mask, w, h, min, s, p);
            foreach (Vector3 o in near)
            {
                if (o.x < p.x) continue;    // 한 쌍에 한 번만
                int steps = Mathf.CeilToInt((o - p).magnitude / (NodeRadius * 0.5f));
                for (int i = 1; i < steps; i++) Stamp(mask, w, h, min, s, Vector3.Lerp(p, o, (float)i / steps));
            }
        }
    }

    static void Stamp(bool[] mask, int w, int h, Vector2 min, float s, Vector3 p)
    {
        float r = NodeRadius * s;
        float cx = (p.x - min.x) * s, cz = (p.z - min.y) * s;
        for (int z = Mathf.Max(0, (int)(cz - r)); z <= Mathf.Min(h - 1, (int)(cz + r)); z++)
            for (int x = Mathf.Max(0, (int)(cx - r)); x <= Mathf.Min(w - 1, (int)(cx + r)); x++)
                if ((x + 0.5f - cx) * (x + 0.5f - cx) + (z + 0.5f - cz) * (z + 0.5f - cz) <= r * r) mask[z * w + x] = true;
    }

    // ---------------------------------------------------------------- 모양 다듬기

    /// <summary>grow: true면 r픽셀 넓히고, false면 r픽셀 줄인다.</summary>
    static bool[] Within(bool[] mask, int w, int h, float r, bool grow)
    {
        float[] d = Distance(mask, w, h, grow);
        var o = new bool[mask.Length];
        for (int i = 0; i < o.Length; i++) o[i] = grow ? d[i] <= r : d[i] > r;
        return o;
    }

    /// <summary>값이 target인 가장 가까운 픽셀까지의 거리 (두 번 훑는 근사).</summary>
    static float[] Distance(bool[] mask, int w, int h, bool target)
    {
        const float D = 1.4142f;
        var d = new float[mask.Length];
        for (int i = 0; i < d.Length; i++) d[i] = mask[i] == target ? 0f : 1e6f;
        for (int z = 0; z < h; z++)
            for (int x = 0; x < w; x++)
            {
                int i = z * w + x;
                float v = d[i];
                if (x > 0) v = Mathf.Min(v, d[i - 1] + 1f);
                if (z > 0)
                {
                    v = Mathf.Min(v, d[i - w] + 1f);
                    if (x > 0) v = Mathf.Min(v, d[i - w - 1] + D);
                    if (x < w - 1) v = Mathf.Min(v, d[i - w + 1] + D);
                }
                d[i] = v;
            }
        for (int z = h - 1; z >= 0; z--)
            for (int x = w - 1; x >= 0; x--)
            {
                int i = z * w + x;
                float v = d[i];
                if (x < w - 1) v = Mathf.Min(v, d[i + 1] + 1f);
                if (z < h - 1)
                {
                    v = Mathf.Min(v, d[i + w] + 1f);
                    if (x > 0) v = Mathf.Min(v, d[i + w - 1] + D);
                    if (x < w - 1) v = Mathf.Min(v, d[i + w + 1] + D);
                }
                d[i] = v;
            }
        return d;
    }

    /// <summary>갈 수 있는 곳으로 둘러싸인 작은 구멍을 메우고, 혼자 떨어진 작은 조각은 지운다.</summary>
    static void FillHoles(bool[] mask, int w, int h, int maxPixels)
    {
        var seen = new bool[mask.Length];
        var stack = new Stack<int>();
        var region = new List<int>();
        for (int start = 0; start < mask.Length; start++)
        {
            if (seen[start]) continue;
            bool value = mask[start];
            bool edge = false;
            region.Clear();
            stack.Push(start);
            seen[start] = true;
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                region.Add(i);
                int x = i % w, z = i / w;
                if (x == 0 || z == 0 || x == w - 1 || z == h - 1) edge = true;
                if (x > 0 && !seen[i - 1] && mask[i - 1] == value) { seen[i - 1] = true; stack.Push(i - 1); }
                if (x < w - 1 && !seen[i + 1] && mask[i + 1] == value) { seen[i + 1] = true; stack.Push(i + 1); }
                if (z > 0 && !seen[i - w] && mask[i - w] == value) { seen[i - w] = true; stack.Push(i - w); }
                if (z < h - 1 && !seen[i + w] && mask[i + w] == value) { seen[i + w] = true; stack.Push(i + w); }
            }
            bool flip = value ? region.Count < 400 : !edge && region.Count < maxPixels;
            if (flip) foreach (int i in region) mask[i] = !value;
        }
    }
}
