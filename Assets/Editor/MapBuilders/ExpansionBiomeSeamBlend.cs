using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace LastTruck.EditorTools
{
    /// <summary>
    /// 확장 지역(10_Expansion/Ground) 바닥 타일의 생물군계 경계(습지↔고원↔초원)가 23m 격자를 따라 자로 잰 듯 똑바로 잘려 보이는 것을 고친다.
    ///
    /// 바닥 색은 팔레트 텍스처의 칸(UV)으로 정해진다. 그래서 경계 근처 삼각형 중 일부를 이웃 생물군계의 팔레트 칸으로 바꿔
    ///  1) 경계선을 월드 좌표 노이즈로 구불구불하게 휘고 (domain warp, 최대 약 6m),
    ///  2) 경계 근처(7m 안)에 이웃 색 얼룩을 드문드문 흩뿌린다 (가까울수록 많이).
    /// 바뀐 삼각형은 정점을 따로 떼어(공유 안 함) 한 색으로 칠하므로 팔레트 칸 사이가 번져 엉뚱한 색이 끼지 않는다.
    /// 위치/노멀은 그대로라 높이, 충돌, 조명은 달라지지 않는다.
    ///
    /// 처리한 메시는 이름 끝에 "_seam_v{원래 정점 수}"를 붙여 두어 다시 실행해도 건너뛴다.
    /// (확장 지역을 OpenWorldExpansionBuilder로 다시 만들면 이 도구도 다시 실행하면 된다.)
    /// </summary>
    public static class ExpansionBiomeSeamBlend
    {
        private const float Tile = 23f;
        private const string GroundPath = "Map/10_Expansion/Ground";
        private const string Mark = "_seam_v";

        private const float WarpBig = 8f, WarpBigScale = 22f;
        private const float WarpSmall = 1.6f, WarpSmallScale = 4.2f;
        private const float IslandRange = 7f;
        private const float SubEdge = 0.9f;      // 경계 띠를 이 길이 이하 삼각형으로 나눈다
        private const float BandWidth = 10.5f;   // 다른 생물군계 타일에서 이 거리 안만 나눈다 (휨 최대 약 9.6m)

        private class TileInfo
        {
            public string biome;
            public Transform tf;
            public Mesh mesh;
            public int nativeCount;       // 원래 정점 수 (뒤에 붙인 복제 정점은 조회에서 뺀다)
            public Vector3[] world;
            public Vector2[] uv;
            public Dictionary<int, List<int>> buckets;
            public Vector2 center;
        }

        [MenuItem("Tools/Last Truck/Map: Blend Expansion Biome Seams")]
        public static void Run()
        {
            Debug.Log("[SeamBlend] " + Apply());
        }

        public static string Apply()
        {
            GameObject root = GameObject.Find(GroundPath);
            if (root == null) return "바닥 타일 루트를 찾지 못했습니다: " + GroundPath;

            var tiles = new Dictionary<Vector2Int, TileInfo>();
            bool haveOrigin = false;
            Vector2 origin = Vector2.zero;
            int skippedNames = 0, misaligned = 0;

            foreach (Transform t in root.transform)
            {
                string[] p = t.name.Split('_');   // EXP_Tile_{Biome}_{i}_{j}
                int i, j;
                if (p.Length < 5 || !int.TryParse(p[p.Length - 2], out i) || !int.TryParse(p[p.Length - 1], out j)) { skippedNames++; continue; }
                MeshFilter mf = t.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;

                if (!haveOrigin)
                {
                    origin = new Vector2(t.position.x - i * Tile, t.position.z - j * Tile);
                    haveOrigin = true;
                }
                Vector2 expect = origin + new Vector2(i * Tile, j * Tile);
                if (Vector2.Distance(expect, new Vector2(t.position.x, t.position.z)) > 0.5f) { misaligned++; continue; }

                Mesh mesh = mf.sharedMesh;
                int native = mesh.vertexCount;
                int at = mesh.name.LastIndexOf(Mark);
                if (at >= 0) int.TryParse(mesh.name.Substring(at + Mark.Length), out native);

                var info = new TileInfo { biome = p[2], tf = t, mesh = mesh, nativeCount = Mathf.Min(native, mesh.vertexCount), center = expect };
                Vector3[] v = mesh.vertices;
                info.world = new Vector3[v.Length];
                for (int k = 0; k < v.Length; k++) info.world[k] = t.TransformPoint(v[k]);
                info.uv = mesh.uv;
                info.buckets = new Dictionary<int, List<int>>();
                for (int k = 0; k < info.nativeCount; k++)
                {
                    int key = BucketKey(info.world[k]);
                    List<int> list;
                    if (!info.buckets.TryGetValue(key, out list)) { list = new List<int>(); info.buckets[key] = list; }
                    list.Add(k);
                }
                tiles[new Vector2Int(i, j)] = info;
            }
            if (tiles.Count == 0) return "타일이 없습니다.";

            int changedTiles = 0, changedTris = 0, alreadyDone = 0;
            var neighbours = new Vector2Int[] {
                new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1),
                new Vector2Int(1, 1), new Vector2Int(1, -1), new Vector2Int(-1, 1), new Vector2Int(-1, -1) };

            foreach (KeyValuePair<Vector2Int, TileInfo> kv in tiles)
            {
                TileInfo a = kv.Value;
                if (a.mesh.name.Contains(Mark)) { alreadyDone++; continue; }

                // 이웃에 다른 생물군계가 없으면 건드릴 것이 없다
                bool border = false;
                foreach (Vector2Int d in neighbours)
                {
                    TileInfo n;
                    if (tiles.TryGetValue(kv.Key + d, out n) && n.biome != a.biome) { border = true; break; }
                }
                if (!border) continue;

                int painted = ProcessTile(tiles, origin, kv.Key, a, neighbours);
                if (painted == 0) continue;
                changedTiles++;
                changedTris += painted;
            }

            AssetDatabase.SaveAssets();
            return "경계 타일 " + changedTiles + "개, 삼각형 " + changedTris + "개 색을 바꿨습니다 (이미 처리됨 " + alreadyDone + ", 이름 건너뜀 " + skippedNames + ", 격자 어긋남 " + misaligned + ", 전체 " + tiles.Count + ").";
        }

        /// <summary>이 삼각형(중심 c)이 이웃 생물군계 색을 가져야 하면 그 팔레트 칸을 돌려준다.</summary>
        private static bool TryForeign(Dictionary<Vector2Int, TileInfo> tiles, Vector2 origin, Vector2Int self, TileInfo a, Vector3 c,
                                       Vector2Int[] neighbours, out Vector2 uv)
        {
            uv = Vector2.zero;

            // 1) 휘어진 경계: 노이즈로 밀어 본 자리가 다른 생물군계 타일이면 그쪽 색
            Vector2 q = new Vector2(c.x, c.z) + Warp(c.x, c.z);
            Vector2Int cell = CellOf(origin, q);
            TileInfo b;
            if (cell != self && tiles.TryGetValue(cell, out b) && b.biome != a.biome)
                return NearestUv(b, new Vector3(q.x, c.y, q.y), out uv);

            // 2) 경계 근처 얼룩: 가까운 다른 생물군계 타일 쪽 색을 드문드문
            float bestD = IslandRange;
            TileInfo best = null;
            Vector2 bestPoint = Vector2.zero;
            foreach (Vector2Int d in neighbours)
            {
                TileInfo n;
                if (!tiles.TryGetValue(self + d, out n) || n.biome == a.biome) continue;
                Vector2 min = n.center - Vector2.one * (Tile * 0.5f), max = n.center + Vector2.one * (Tile * 0.5f);
                Vector2 cp = new Vector2(Mathf.Clamp(c.x, min.x, max.x), Mathf.Clamp(c.z, min.y, max.y));
                float dist = Vector2.Distance(cp, new Vector2(c.x, c.z));
                if (dist < bestD) { bestD = dist; best = n; bestPoint = cp; }
            }
            if (best == null) return false;
            float island = ValueNoise(c.x / 2.7f + 13.1f, c.z / 2.7f + 71.3f) * 0.7f + ValueNoise(c.x / 1.1f + 3.3f, c.z / 1.1f + 9.9f) * 0.3f;
            float threshold = Mathf.Lerp(0.58f, 0.8f, bestD / IslandRange);
            if (island < threshold) return false;
            // 이웃 타일 안쪽으로 1.5m 들어간 자리의 색 (경계에 붙은 정점의 섞인 색을 피한다)
            Vector2 inward = (bestPoint - new Vector2(c.x, c.z));
            inward = inward.sqrMagnitude > 0.0001f ? inward.normalized : (best.center - new Vector2(c.x, c.z)).normalized;
            Vector2 probe = bestPoint + inward * 1.5f;
            return NearestUv(best, new Vector3(probe.x, c.y, probe.y), out uv);
        }

        /// <summary>
        /// 한 타일 처리: 다른 생물군계 경계에서 BandWidth 안의 삼각형을 SubEdge 이하로 잘게 나눈 뒤(모양/높이 그대로),
        /// 이웃 색을 가져야 하는 작은 삼각형만 정점을 따로 떼어 한 색으로 칠한다. 칠한 삼각형 수를 돌려준다.
        /// </summary>
        private static int ProcessTile(Dictionary<Vector2Int, TileInfo> tiles, Vector2 origin, Vector2Int self, TileInfo a, Vector2Int[] neighbours)
        {
            Mesh m = a.mesh;
            var g = new Geo();
            g.pos = new List<Vector3>(m.vertices);
            g.nrm = new List<Vector3>(m.normals);
            g.uv = new List<Vector2>(m.uv);
            g.tan = new List<Vector4>(m.tangents);
            g.uv2 = new List<Vector2>(m.uv2);
            g.hasN = g.nrm.Count == g.pos.Count;
            g.hasT = g.tan.Count == g.pos.Count;
            g.hasUv2 = g.uv2.Count == g.pos.Count;
            int native = g.pos.Count;
            Matrix4x4 l2w = a.tf.localToWorldMatrix;

            // 1) 경계 띠 안의 삼각형을 잘게 나눈다
            int[] src = m.triangles;
            var tris = new List<int>(src.Length * 3);
            for (int t = 0; t < src.Length; t += 3)
            {
                Vector3 c = l2w.MultiplyPoint3x4((g.pos[src[t]] + g.pos[src[t + 1]] + g.pos[src[t + 2]]) / 3f);
                if (ForeignDistance(tiles, self, a, c, neighbours) > BandWidth) { tris.Add(src[t]); tris.Add(src[t + 1]); tris.Add(src[t + 2]); continue; }
                Subdivide(g, src[t], src[t + 1], src[t + 2], tris, 0);
            }

            // 2) 이웃 색을 가져야 하는 작은 삼각형 고르기
            var paint = new Dictionary<int, Vector2>();
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 p0 = g.pos[tris[t]], p1 = g.pos[tris[t + 1]], p2 = g.pos[tris[t + 2]];
                float e = Mathf.Max(Vector3.Distance(p0, p1), Mathf.Max(Vector3.Distance(p1, p2), Vector3.Distance(p2, p0)));
                if (e > SubEdge * 1.01f) continue;   // 띠 밖(안 나눈) 큰 삼각형
                Vector3 c = l2w.MultiplyPoint3x4((p0 + p1 + p2) / 3f);
                Vector2 uv;
                if (TryForeign(tiles, origin, self, a, c, neighbours, out uv)) paint[t] = uv;
            }
            if (paint.Count == 0) return 0;

            // 3) 칠할 삼각형은 정점을 따로 떼어 한 색으로 (팔레트 칸 사이가 번지지 않게)
            foreach (KeyValuePair<int, Vector2> kv in paint)
                for (int k = 0; k < 3; k++)
                {
                    int s = tris[kv.Key + k];
                    int d = g.pos.Count;
                    g.pos.Add(g.pos[s]);
                    if (g.hasN) g.nrm.Add(g.nrm[s]);
                    if (g.hasT) g.tan.Add(g.tan[s]);
                    if (g.hasUv2) g.uv2.Add(g.uv2[s]);
                    g.uv.Add(kv.Value);
                    tris[kv.Key + k] = d;
                }

            m.indexFormat = g.pos.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            m.SetTriangles(new int[0], 0, false);
            m.SetVertices(g.pos);
            if (g.hasN) m.SetNormals(g.nrm);
            if (g.hasT) m.SetTangents(g.tan);
            m.SetUVs(0, g.uv);
            if (g.hasUv2) m.SetUVs(1, g.uv2);
            m.SetTriangles(tris, 0, true);
            m.name = m.name + Mark + native;
            EditorUtility.SetDirty(m);

            // 충돌 메시가 같은 메시를 쓰면 다시 굽게 한다 (표면은 그대로)
            MeshCollider mc = a.tf.GetComponent<MeshCollider>();
            if (mc != null && mc.sharedMesh == m) { mc.sharedMesh = null; mc.sharedMesh = m; }
            return paint.Count;
        }

        private class Geo
        {
            public List<Vector3> pos, nrm;
            public List<Vector2> uv, uv2;
            public List<Vector4> tan;
            public bool hasN, hasT, hasUv2;
            public readonly Dictionary<long, int> mids = new Dictionary<long, int>();
        }

        /// <summary>가장 긴 변을 반으로 자르기를 모든 변이 SubEdge 이하가 될 때까지. 변 길이로만 정해지므로 맞닿은 삼각형끼리 같은 자리에서 잘린다.</summary>
        private static void Subdivide(Geo g, int a, int b, int c, List<int> outTris, int depth)
        {
            float ab = Vector3.Distance(g.pos[a], g.pos[b]), bc = Vector3.Distance(g.pos[b], g.pos[c]), ca = Vector3.Distance(g.pos[c], g.pos[a]);
            float e = Mathf.Max(ab, Mathf.Max(bc, ca));
            if (e <= SubEdge || depth > 10) { outTris.Add(a); outTris.Add(b); outTris.Add(c); return; }
            if (ab >= bc && ab >= ca) { int mm = Mid(g, a, b); Subdivide(g, a, mm, c, outTris, depth + 1); Subdivide(g, mm, b, c, outTris, depth + 1); }
            else if (bc >= ca) { int mm = Mid(g, b, c); Subdivide(g, a, b, mm, outTris, depth + 1); Subdivide(g, a, mm, c, outTris, depth + 1); }
            else { int mm = Mid(g, c, a); Subdivide(g, a, b, mm, outTris, depth + 1); Subdivide(g, mm, b, c, outTris, depth + 1); }
        }

        private static int Mid(Geo g, int a, int b)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            int idx;
            if (g.mids.TryGetValue(key, out idx)) return idx;
            idx = g.pos.Count;
            g.pos.Add((g.pos[a] + g.pos[b]) * 0.5f);
            if (g.hasN) g.nrm.Add((g.nrm[a] + g.nrm[b]).normalized);
            if (g.hasT) g.tan.Add((g.tan[a] + g.tan[b]) * 0.5f);
            if (g.hasUv2) g.uv2.Add((g.uv2[a] + g.uv2[b]) * 0.5f);
            g.uv.Add((g.uv[a] + g.uv[b]) * 0.5f);   // 원래 색 보간과 똑같다 (선형)
            g.mids[key] = idx;
            return idx;
        }

        /// <summary>c에서 가장 가까운 다른 생물군계 타일까지의 수평 거리 (없으면 큰 값).</summary>
        private static float ForeignDistance(Dictionary<Vector2Int, TileInfo> tiles, Vector2Int self, TileInfo a, Vector3 c, Vector2Int[] neighbours)
        {
            float best = float.MaxValue;
            foreach (Vector2Int d in neighbours)
            {
                TileInfo n;
                if (!tiles.TryGetValue(self + d, out n) || n.biome == a.biome) continue;
                Vector2 min = n.center - Vector2.one * (Tile * 0.5f), max = n.center + Vector2.one * (Tile * 0.5f);
                Vector2 cp = new Vector2(Mathf.Clamp(c.x, min.x, max.x), Mathf.Clamp(c.z, min.y, max.y));
                best = Mathf.Min(best, Vector2.Distance(cp, new Vector2(c.x, c.z)));
            }
            return best;
        }

        // ---------------------------------------------------------------- 보조

        private static Vector2Int CellOf(Vector2 origin, Vector2 p)
        {
            return new Vector2Int(Mathf.RoundToInt((p.x - origin.x) / Tile), Mathf.RoundToInt((p.y - origin.y) / Tile));
        }

        private static int BucketKey(Vector3 w)
        {
            int x = Mathf.FloorToInt(w.x), z = Mathf.FloorToInt(w.z);
            return (x * 73856093) ^ (z * 19349663);
        }

        private static bool NearestUv(TileInfo t, Vector3 p, out Vector2 uv)
        {
            uv = Vector2.zero;
            float best = float.MaxValue;
            int bi = -1;
            int cx = Mathf.FloorToInt(p.x), cz = Mathf.FloorToInt(p.z);
            for (int r = 1; r <= 3 && bi < 0; r++)
                for (int dx = -r; dx <= r; dx++)
                    for (int dz = -r; dz <= r; dz++)
                    {
                        List<int> list;
                        if (!t.buckets.TryGetValue(((cx + dx) * 73856093) ^ ((cz + dz) * 19349663), out list)) continue;
                        foreach (int k in list)
                        {
                            Vector3 w = t.world[k];
                            float d = (w.x - p.x) * (w.x - p.x) + (w.z - p.z) * (w.z - p.z);
                            if (d < best) { best = d; bi = k; }
                        }
                    }
            if (bi < 0) return false;
            uv = t.uv[bi];
            return true;
        }

        private static Vector2 Warp(float x, float z)
        {
            float wx = (ValueNoise(x / WarpBigScale, z / WarpBigScale) - 0.5f) * 2f * WarpBig
                     + (ValueNoise(x / WarpSmallScale + 31.7f, z / WarpSmallScale + 11.3f) - 0.5f) * 2f * WarpSmall;
            float wz = (ValueNoise(x / WarpBigScale + 57.1f, z / WarpBigScale + 91.7f) - 0.5f) * 2f * WarpBig
                     + (ValueNoise(x / WarpSmallScale + 5.9f, z / WarpSmallScale + 73.1f) - 0.5f) * 2f * WarpSmall;
            return new Vector2(wx, wz);
        }

        private static float Hash(float x, float z)
        {
            float h = Mathf.Sin(x * 127.1f + z * 311.7f) * 43758.5453f;
            return h - Mathf.Floor(h);
        }

        private static float ValueNoise(float x, float z)
        {
            float ix = Mathf.Floor(x), iz = Mathf.Floor(z);
            float fx = x - ix, fz = z - iz;
            fx = fx * fx * (3f - 2f * fx);
            fz = fz * fz * (3f - 2f * fz);
            float a = Hash(ix, iz), b = Hash(ix + 1f, iz), c = Hash(ix, iz + 1f), d = Hash(ix + 1f, iz + 1f);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
        }
    }
}
