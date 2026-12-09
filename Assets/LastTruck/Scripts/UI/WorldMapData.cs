using System.Collections.Generic;
using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 지도(M)와 미니맵이 함께 쓰는 데이터.
    ///  - 바탕 그림: Resources/UI/WorldMap/WorldMap.png (에디터 메뉴 Tools/Last Truck/Map: Bake World Map Image로 굽는다).
    ///  - 탐색 기록: 내 캐릭터와 동료가 지나간 곳 주변이 밝혀진다 (가 보지 않은 곳은 지도에 아무것도 안 보인다).
    ///    한 판(게임 씬) 동안 기억하고, 새 게임 씬이 열리면 처음부터.
    ///  - 지하 판정: 자원 바로 위가 동굴 천장/땅으로 덮여 있으면 "지하"로 보고 깊이를 기억한다.
    /// </summary>
    public static class WorldMapData
    {
        /// <summary>지도에 담는 월드 범위 (x, z). 바탕 그림을 구울 때도 같은 값을 쓴다.</summary>
        public static readonly Vector2 Min = new Vector2(-880f, -580f);
        public static readonly Vector2 Max = new Vector2(1400f, 1260f);
        public static float Width => Max.x - Min.x;
        public static float Height => Max.y - Min.y;

        public const float RevealRadius = 42f;     // 지나갈 때 밝혀지는 반경 (m)
        private const float CellSize = 4f;         // 탐색 칸 크기 (m)
        // 안 가 본 곳을 덮는 어둠. 완전히 가리지 않아서 처음부터 탐사할 수 있는 곳의 윤곽은 보이고, 가 보면 밝아진다.
        // 갈 수 없는 곳은 바탕 그림이 검은색이라, 이 어둠도 순수한 검은색이어야 가 본 자리만 얼룩져 보이지 않는다.
        private const byte FogAlpha = 178;
        private static readonly Color32 FogColor = new Color32(0, 0, 0, FogAlpha);

        private static Texture2D _map, _mask;
        private static bool _mapTried;
        private static Texture2D _fog;
        private static Color32[] _fogPixels;
        private static byte[] _explored;
        private static int _gw, _gh;
        private static bool _dirty;
        private static int _exploredCells;

        /// <summary>탐색 기록이 바뀔 때마다 1씩 오른다 (지도가 다시 그릴지 판단).</summary>
        public static int Version { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _explored = null; _fogPixels = null; _fog = null; _map = null; _mask = null; _mapTried = false;
            _depth.Clear(); Version = 0; _exploredCells = 0;
        }

        public static Texture2D MapTexture
        {
            get
            {
                LoadTextures();
                return _map;
            }
        }

        /// <summary>갈 수 있는 곳 = 불투명한 흰색, 못 가는 곳 = 투명.</summary>
        public static Texture2D MaskTexture { get { LoadTextures(); return _mask; } }

        private static void LoadTextures()
        {
            if (_mapTried) return;
            _mapTried = true;
            _map = Resources.Load<Texture2D>("UI/WorldMap/WorldMap");
            _mask = Resources.Load<Texture2D>("UI/WorldMap/WorldMapMask");
        }

        public static Texture2D FogTexture { get { Ensure(); return _fog; } }

        private static void Ensure()
        {
            if (_explored != null) return;
            _gw = Mathf.CeilToInt(Width / CellSize);
            _gh = Mathf.CeilToInt(Height / CellSize);
            _explored = new byte[_gw * _gh];
            _fogPixels = new Color32[_gw * _gh];
            for (int i = 0; i < _fogPixels.Length; i++) _fogPixels[i] = FogColor;
            _fog = new Texture2D(_gw, _gh, TextureFormat.RGBA32, false)
            {
                name = "WorldMapFog", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave,
            };
            _fog.SetPixels32(_fogPixels);
            _fog.Apply(false);
            _exploredCells = 0;
        }

        /// <summary>새 게임: 탐색 기록을 지운다.</summary>
        public static void ResetExploration()
        {
            Ensure();
            System.Array.Clear(_explored, 0, _explored.Length);
            for (int i = 0; i < _fogPixels.Length; i++) _fogPixels[i] = FogColor;
            _fog.SetPixels32(_fogPixels);
            _fog.Apply(false);
            _exploredCells = 0;
            _depth.Clear();
            Version++;
        }

        /// <summary>p 주변 radius(m)를 밝힌다. 가장자리는 부드럽게 흐려진다.</summary>
        public static void Reveal(Vector3 p, float radius)
        {
            Ensure();
            float cx = (p.x - Min.x) / CellSize, cz = (p.z - Min.y) / CellSize;
            float rc = radius / CellSize, soft = rc * 0.35f;
            int x0 = Mathf.Max(0, Mathf.FloorToInt(cx - rc)), x1 = Mathf.Min(_gw - 1, Mathf.CeilToInt(cx + rc));
            int z0 = Mathf.Max(0, Mathf.FloorToInt(cz - rc)), z1 = Mathf.Min(_gh - 1, Mathf.CeilToInt(cz + rc));
            bool changed = false;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x + 0.5f - cx, dz = z + 0.5f - cz;
                    float d = Mathf.Sqrt(dx * dx + dz * dz);
                    if (d > rc) continue;
                    byte v = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01((rc - d) / soft));
                    int i = z * _gw + x;
                    if (v <= _explored[i]) continue;
                    if (_explored[i] < 128 && v >= 128) _exploredCells++;
                    _explored[i] = v;
                    Color32 c = FogColor;
                    c.a = (byte)(FogAlpha * (255 - v) / 255);
                    _fogPixels[i] = c;
                    changed = true;
                }
            if (changed) _dirty = true;
        }

        /// <summary>밝혀진 칸을 텍스처에 올린다 (탐색기가 몇 번에 한 번 부른다).</summary>
        public static void FlushFog()
        {
            if (!_dirty || _fog == null) return;
            _dirty = false;
            _fog.SetPixels32(_fogPixels);
            _fog.Apply(false);
            Version++;
        }

        public static bool IsExplored(Vector3 p)
        {
            if (_explored == null) return false;
            int x = Mathf.FloorToInt((p.x - Min.x) / CellSize), z = Mathf.FloorToInt((p.z - Min.y) / CellSize);
            if (x < 0 || z < 0 || x >= _gw || z >= _gh) return false;
            return _explored[z * _gw + x] >= 128;
        }

        /// <summary>지도에서 땅이 있는 범위 중 밝혀진 비율 (대략, 0~1). 지도 전체 칸이 아니라 땅 면적(약 1/2)을 기준으로 본다.</summary>
        public static float ExploredFraction => _explored == null ? 0f : Mathf.Clamp01(_exploredCells / (_gw * _gh * 0.5f));

        // ---------------------------------------------------------------- 지하 판정

        private static readonly Dictionary<int, float> _depth = new Dictionary<int, float>();
        private static readonly RaycastHit[] _hits = new RaycastHit[24];

        /// <summary>
        /// 자원이 땅/동굴 천장 아래에 묻혀 있으면 그 위 지면까지의 깊이(m), 하늘이 뚫려 있으면 0. 대상마다 한 번만 계산한다.
        /// 자원 자리와 그 둘레 6곳(반경 4m)에서 위→아래로 광선을 쏴서, 모두 자원보다 3.5m 넘게 위의 넓은 지형(폭 6m 이상)에
        /// 막히면 "지하". 나무·풀(채집물, 트럭 통과 레이어)은 천장으로 치지 않는다. 그래서 나무 그늘이나 절벽에 박힌 광석은 지하가 아니다.
        /// </summary>
        public static float DepthBelowSurface(Component node)
        {
            if (node == null) return 0f;
            int id = node.GetInstanceID();
            if (_depth.TryGetValue(id, out float cached)) return cached;

            Vector3 p = node.transform.position;
            float depth = CoverAbove(node.transform, p, p);
            for (int k = 0; k < 6 && depth > 0f; k++)
            {
                float a = k * Mathf.PI / 3f;
                float d = CoverAbove(node.transform, p, p + new Vector3(Mathf.Cos(a) * 4f, 0f, Mathf.Sin(a) * 4f));
                depth = d > 0f ? Mathf.Min(depth, d) : 0f;
            }
            _depth[id] = depth;
            return depth;
        }

        private static int _truckPassLayer = -2;

        /// <summary>sample 지점 위가 막혀 있으면 막힌 높이 - 자원 높이, 하늘이 보이면 0.</summary>
        private static float CoverAbove(Transform node, Vector3 nodePos, Vector3 sample)
        {
            if (_truckPassLayer == -2) _truckPassLayer = LayerMask.NameToLayer("TruckPass");
            int n = Physics.RaycastNonAlloc(new Vector3(sample.x, 800f, sample.z), Vector3.down, _hits, 900f, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(_hits, 0, n, HitComparer.Instance);
            for (int i = 0; i < n; i++)
            {
                Collider c = _hits[i].collider;
                if (c == null || c.attachedRigidbody != null) continue;
                Transform t = c.transform;
                if (t.IsChildOf(node) || node.IsChildOf(t)) continue;
                if (_hits[i].point.y < nodePos.y + 3.5f) return 0f;   // 자원 높이까지 내려왔다: 하늘이 뚫려 있다
                if (c.gameObject.layer == _truckPassLayer) continue;    // 나무·풀·작은 바위
                if (c.GetComponentInParent<CraftingSystem.GatherableProp>() != null) continue;
                Vector3 s = c.bounds.size;
                if (Mathf.Max(s.x, s.z) < 6f && !c.CompareTag("Ground")) continue;   // 작은 소품은 천장이 아니다
                return _hits[i].point.y - nodePos.y;
            }
            return 0f;
        }

        private class HitComparer : IComparer<RaycastHit>
        {
            public static readonly HitComparer Instance = new HitComparer();
            public int Compare(RaycastHit a, RaycastHit b) => a.distance.CompareTo(b.distance);
        }

        // ---------------------------------------------------------------- 구역 이름

        public struct Place
        {
            public string name;
            public Vector2 pos;
            public bool big;   // 큰 지역 이름(크게) / 작은 장소(작게)
        }

        private static readonly Place[] FixedPlaces =
        {
            new Place { name = "시작 지역", pos = new Vector2(10f, 15f), big = true },
            new Place { name = "서쪽 숲", pos = new Vector2(-347f, 33f), big = true },
            new Place { name = "지하 동굴", pos = new Vector2(265f, -150f), big = true },
            new Place { name = "숲 광산 초원", pos = new Vector2(-356f, 372f), big = true },
            new Place { name = "사막", pos = new Vector2(-330f, 820f), big = true },
            new Place { name = "채석장", pos = new Vector2(160f, 880f), big = true },
            new Place { name = "폐허 도시", pos = new Vector2(958f, -7f), big = true },
            new Place { name = "푸른 초원", pos = new Vector2(20f, 212f), big = true },
            new Place { name = "바위 고원", pos = new Vector2(407f, 202f), big = true },
            new Place { name = "안개 늪", pos = new Vector2(512f, -132f), big = true },
        };

        /// <summary>큰 지역 이름들 (지도 굽기에서 갈 수 있는 땅을 찾는 시작점으로도 쓴다).</summary>
        public static IReadOnlyList<Place> BigPlaces => FixedPlaces;

        private static List<Place> _places;

        /// <summary>지도에 쓰는 장소 이름 (고정 지역 + 씬의 ZoneMarker: 광산 동굴, 독버섯 군락 등).</summary>
        public static List<Place> Places
        {
            get
            {
                if (_places != null) return _places;
                _places = new List<Place>(FixedPlaces);
                foreach (ZoneMarker m in Object.FindObjectsByType<ZoneMarker>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    if (m == null || string.IsNullOrEmpty(m.zoneName)) continue;
                    Vector3 c = m.transform.position;
                    if (m.radius <= 0f)
                    {
                        // 범위를 모델로 정하는 표식(광산 동굴 등)은 오브젝트가 원점에 있다 → 모델 가운데
                        bool first = true;
                        Bounds b = default;
                        foreach (Renderer r in m.GetComponentsInChildren<Renderer>(true))
                        {
                            if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds);
                        }
                        if (!first) c = b.center;
                    }
                    _places.Add(new Place { name = m.zoneName, pos = new Vector2(c.x, c.z), big = false });
                }
                return _places;
            }
        }

        internal static void ForgetPlaces() => _places = null;
    }

    /// <summary>
    /// 탐색기: 0.25초마다 내 캐릭터와 동료 주변을 지도에 밝힌다. 게임 씬이 새로 열리면 기록을 지운다.
    /// 씬에 둘 필요 없이 자동으로 만들어진다.
    /// </summary>
    public class WorldMapExplorer : MonoBehaviour
    {
        private static WorldMapExplorer _instance;
        private float _next;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (_instance != null) return;
            var go = new GameObject("WorldMapExplorer");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<WorldMapExplorer>();
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _instance = null;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        private static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            if (mode != UnityEngine.SceneManagement.LoadSceneMode.Single) return;
            WorldMapData.ResetExploration();
            WorldMapData.ForgetPlaces();
        }

        private void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;

            GameObject me = CraftingSystem.GatherRules.Player;
            if (me != null) WorldMapData.Reveal(me.transform.position, WorldMapData.RevealRadius);
            foreach (Networking.NetworkPlayer p in Networking.NetworkPlayer.All)
                if (p != null && !p.IsLocal) WorldMapData.Reveal(p.transform.position, WorldMapData.RevealRadius);
            WorldMapData.FlushFog();
        }
    }
}
