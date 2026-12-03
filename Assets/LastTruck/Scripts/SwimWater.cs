using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LastTruck
{
    /// <summary>
    /// 물(호수·연못·동굴 호수·강·바다)에 들어가 헤엄치기 위한 물 정보. 씬에 따로 둘 것이 없다 (처음 쓸 때 맵을 훑는다).
    ///
    /// - 물 = 물 재질(LT_Water_*, ForestPondWater, TD_Water, 이름에 Water가 든 PurePoly 투명 재질)을 쓰는 납작하고 넓은 수면.
    /// - 수면 콜라이더는 그대로 둔다: 트럭, 떨어진 아이템, 낚시, 좀비 길찾기는 지금처럼 수면을 쓴다.
    ///   플레이어 몸만 <see cref="KeepIgnoring"/>(Physics.IgnoreCollision)으로 수면을 통과해 물에 들어간다.
    /// - 콜라이더가 없는 물(숲 연못)에는 낚시(FishingController)와 같은 얇은 트리거 상자를 붙여 수면 높이를 알 수 있게 한다.
    /// - 깊이 = 수면 높이 - 발 높이. 발과 수면 사이에 바위(물 밑 동굴 천장 등)가 있으면 물로 보지 않는다.
    /// - 위치와 고정된 맵만 보고 계산하므로 멀티플레이에서 호스트와 각자 예측이 같은 결과를 낸다.
    /// </summary>
    public static class SwimWater
    {
        // ---- 규칙 (캐릭터 키 약 1.5m 기준) ----

        /// <summary>발이 수면에서 이만큼(m) 아래로 들어가면 깊은 물(헤엄 상태)이다.</summary>
        public const float EnterDepth = 1.05f;
        /// <summary>깊은 물에서 바닥을 딛고 이보다 얕아지면 다시 보통 걷기 (들어가는 깊이와 차이를 둬서 경계에서 깜빡이지 않게).</summary>
        public const float ExitDepth = 0.85f;
        /// <summary>스페이스바로 떠오르면 발을 수면 아래 이 깊이에 띄운다 (어깨쯤이 수면).</summary>
        public const float FloatDepth = 1.0f;
        /// <summary>깊은 물에서 스페이스바를 누르고 있으면 이 속도(m/s)로 떠오른다.</summary>
        public const float RiseSpeed = 2.5f;
        /// <summary>깊은 물에서 스페이스바를 떼면 이 속도(m/s)로 천천히 가라앉아 바닥을 걷는다.</summary>
        public const float SinkSpeed = 1.2f;
        /// <summary>이 깊이(m)부터는 물속을 걷느라 느려진다.</summary>
        public const float WadeDepth = 0.45f;
        /// <summary>물속을 걸을 때 이동 속도 배율.</summary>
        public const float WadeSpeedScale = 0.75f;
        /// <summary>깊은 물에서 이동 속도 배율 (떠 있을 때도, 바닥을 걸을 때도. Shift로 빨리 가면 스태미나를 쓴다).</summary>
        public const float SwimSpeedScale = 0.55f;
        /// <summary>물가 턱이 수면보다 이만큼(m)까지 높으면 헤엄치다 올라갈 수 있다.</summary>
        public const float MaxLedgeAboveSurface = 1.0f;
        /// <summary>좀비는 수면 아래 바닥이 이보다 깊은 물에는 들어가지 않는다 (물가에서 기다린다).</summary>
        public const float MonsterMaxDepth = 0.3f;

        /// <summary>발 위로 이만큼(m) 위에서부터 수면을 찾는다 (가장 깊은 호수가 약 5m라 빠르게 떨어져 깊이 가라앉아도 찾게).</summary>
        private const float SearchUp = 6f;

        // ---- 물 목록 ----

        private static readonly List<Collider> Surfaces = new List<Collider>();
        private static readonly HashSet<Collider> SurfaceSet = new HashSet<Collider>();
        private static readonly RaycastHit[] Hits = new RaycastHit[64];
        private static int _scannedScene = -1;
        private static int _version;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Surfaces.Clear();
            SurfaceSet.Clear();
            _scannedScene = -1;
            _version++;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => _scannedScene = -1;   // 다음에 쓸 때 다시 훑는다

        /// <summary>찾은 수면 개수 (테스트/확인용).</summary>
        public static int Count { get { EnsureScanned(); return Surfaces.Count; } }

        /// <summary>이 콜라이더가 수면인가.</summary>
        public static bool IsWater(Collider c)
        {
            if (c == null) return false;
            EnsureScanned();
            return SurfaceSet.Contains(c);
        }

        private static void EnsureScanned()
        {
            int scene = SceneManager.GetActiveScene().handle;
            if (_scannedScene == scene) return;
            _scannedScene = scene;
            Surfaces.Clear();
            SurfaceSet.Clear();
            _version++;

            var materialIsWater = new Dictionary<Material, int>();   // 0 아님, 1 물, 2 이름에 Water가 든 렌더러만 물
            foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r is ParticleSystemRenderer) continue;
                Material m = r.sharedMaterial;
                if (m == null) continue;
                if (!materialIsWater.TryGetValue(m, out int kind))
                {
                    kind = WaterMaterialKind(m.name);
                    materialIsWater[m] = kind;
                }
                if (kind == 0 || (kind == 2 && !r.name.Contains("Water"))) continue;
                if (r.GetComponentInParent<Rigidbody>() != null) continue;   // 움직이는 물체(트럭 등)에 붙은 것은 제외

                Collider c = r.GetComponent<Collider>();
                if (c == null) c = AddSurfaceTrigger(r);
                if (c == null || !c.enabled) continue;

                Bounds b = c.bounds;
                if (b.size.y > 1f || b.size.x < 2f || b.size.z < 2f) continue;   // 납작하고 넓은 수면만 (물통 같은 소품 제외)
                if (SurfaceSet.Add(c)) Surfaces.Add(c);
            }
        }

        private static int WaterMaterialKind(string n)
        {
            if (n.StartsWith("LT_Water") || n.StartsWith("ForestPondWater") || n.StartsWith("TD_Water")) return 1;
            return n.StartsWith("PP_Standard_Material_Transparent") ? 2 : 0;
        }

        /// <summary>콜라이더가 없는 물에 얇은 트리거 상자를 붙인다 (FishingController와 같은 모양이라 낚시도 이것을 그대로 쓴다).</summary>
        private static Collider AddSurfaceTrigger(Renderer r)
        {
            var filter = r.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return null;
            Bounds local = filter.sharedMesh.bounds;
            var box = r.gameObject.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = local.center;
            box.size = new Vector3(local.size.x, Mathf.Max(0.05f, local.size.y), local.size.z);
            return box;
        }

        // ---- 플레이어 몸이 수면을 통과하게 ----

        /// <summary><see cref="KeepIgnoring"/>가 쓰는 상태 (플레이어마다 하나).</summary>
        public struct IgnoreState
        {
            internal int Version;
            internal float NextTime;
        }

        /// <summary>
        /// 플레이어 몸(CharacterController/캡슐)이 모든 수면 콜라이더를 통과하게 한다. 매 틱 불러도 된다
        /// (씬이 바뀌어 물을 다시 훑었거나 2초가 지났을 때만 다시 적용한다).
        /// </summary>
        public static void KeepIgnoring(Collider body, ref IgnoreState state)
        {
            if (body == null || !body.enabled || !body.gameObject.activeInHierarchy) return;
            EnsureScanned();
            if (state.Version == _version && Time.unscaledTime < state.NextTime) return;
            state.Version = _version;
            state.NextTime = Time.unscaledTime + 2f;
            for (int i = 0; i < Surfaces.Count; i++)
            {
                Collider c = Surfaces[i];
                if (c == null || c.isTrigger || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                Physics.IgnoreCollision(body, c, true);
            }
        }

        // ---- 물 깊이 ----

        /// <summary>레이에서 뺄 것: 자기 몸, 움직이는 것(트럭/아이템/다른 플레이어), 몬스터.</summary>
        private static bool IsIgnored(Collider c, Transform self)
        {
            if (c == null) return true;
            if (self != null && c.transform.IsChildOf(self)) return true;
            if (c.attachedRigidbody != null || c is CharacterController) return true;
            return c.GetComponentInParent<UnityEngine.AI.NavMeshAgent>() != null;
        }

        /// <summary>
        /// 발 위치의 물 깊이(수면 높이 - 발 높이, m)와 수면 높이. 그 자리에 물이 없으면 false.
        /// 발이 수면보다 위에 있으면 깊이는 음수다. self = 자기 몸 (레이에서 뺀다).
        /// </summary>
        public static bool TrySample(Vector3 feet, Transform self, out float depth, out float surfaceY)
        {
            depth = 0f;
            surfaceY = 0f;
            EnsureScanned();
            if (Surfaces.Count == 0) return false;

            Vector3 origin = feet + Vector3.up * SearchUp;
            int n = Physics.RaycastNonAlloc(origin, Vector3.down, Hits, SearchUp + 0.6f, ~0, QueryTriggerInteraction.Collide);
            float waterDistance = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                if (Hits[i].distance < waterDistance && SurfaceSet.Contains(Hits[i].collider))
                {
                    waterDistance = Hits[i].distance;
                    surfaceY = Hits[i].point.y;
                }
            }
            if (waterDistance == float.MaxValue) return false;

            // 수면과 몸 사이에 바위가 있으면 이 물 밑(동굴 등)에 있는 것이지 물속이 아니다
            for (int i = 0; i < n; i++)
            {
                Collider c = Hits[i].collider;
                if (c.isTrigger || SurfaceSet.Contains(c) || IsIgnored(c, self)) continue;
                if (Hits[i].distance > waterDistance && Hits[i].point.y > feet.y + 0.3f) return false;
            }

            depth = surfaceY - feet.y;
            return true;
        }

        /// <summary>헤엄치다 물에서 나와 다시 걸을지/헤엄치기 시작할지 정한다. 헤엄쳐야 하면 true.</summary>
        public static bool NextSwimState(bool swimming, bool hasWater, float depth, bool grounded, bool climbing)
        {
            if (!hasWater) return false;
            if (!swimming) return depth >= EnterDepth;
            if (climbing) return true;                        // 물가 턱을 오르는 중에는 다 올라갈 때까지 헤엄 상태 유지
            if (depth < 0.3f) return false;                   // 물 밖으로 나왔다
            return !(grounded && depth < ExitDepth);          // 바닥을 딛고 얕아지면 걷는다
        }

        /// <summary>
        /// 깊은 물에서 위아래 속도. rise(스페이스바를 누르고 있음)면 수면까지 떠올라 머리를 내밀고 떠 있고,
        /// 아니면 천천히 가라앉아 바닥을 걷는다. 빠르게 떨어져 들어오면 그 속도가 물에서 서서히 줄어든다.
        /// </summary>
        public static float SwimVerticalVelocity(float currentVy, float depth, bool rise, float dt)
        {
            float target = rise
                ? Mathf.Clamp((depth - FloatDepth) * 2.5f, -1.5f, RiseSpeed)   // 깊으면 위로(+), 수면에 닿으면 그 높이에 머문다
                : -SinkSpeed;
            return Mathf.MoveTowards(currentVy, target, 28f * dt);
        }

        /// <summary>
        /// 헤엄치는 중 가는 쪽(dir)이 물가 턱인가. 턱 윗면이 발보다 높고 수면 + MaxLedgeAboveSurface 이하이면 true (위로 올려 준다).
        /// reach = 몸 중심에서 앞쪽으로 볼 거리 (반지름 + 여유).
        /// </summary>
        public static bool TryFindLedge(Vector3 feet, Vector3 dir, float surfaceY, float reach, Transform self, out float ledgeY)
        {
            ledgeY = 0f;
            if (surfaceY - feet.y > FloatDepth + 0.5f) return false;   // 수면 가까이 떠 있을 때만 (바닥에서는 스페이스바로 먼저 떠올라야 한다)
            Vector3 top = new Vector3(feet.x, surfaceY + MaxLedgeAboveSurface + 0.2f, feet.z) + dir * reach;
            float length = MaxLedgeAboveSurface + 0.2f + FloatDepth + 0.2f;
            int n = Physics.RaycastNonAlloc(top, Vector3.down, Hits, length, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            RaycastHit hit = default;
            for (int i = 0; i < n; i++)
            {
                if (Hits[i].distance >= best || SurfaceSet.Contains(Hits[i].collider) || IsIgnored(Hits[i].collider, self)) continue;
                best = Hits[i].distance;
                hit = Hits[i];
            }
            if (best == float.MaxValue || hit.normal.y < 0.6f) return false;   // 턱이 없거나 윗면이 너무 가파르다
            ledgeY = hit.point.y;
            return ledgeY > feet.y + 0.1f;
        }

        // ---- 좀비 ----

        /// <summary>좀비가 이 위치에 서면 물에 들어간 것인가 (위에서 처음 닿는 것이 수면이고, 그 밑 바닥이 MonsterMaxDepth보다 깊다).</summary>
        public static bool IsDeepForMonster(Vector3 position, Transform self)
        {
            EnsureScanned();
            if (Surfaces.Count == 0) return false;

            int n = Physics.RaycastNonAlloc(position + Vector3.up * 2.5f, Vector3.down, Hits, 10.5f, ~0, QueryTriggerInteraction.Collide);
            float first = float.MaxValue;
            Collider firstCollider = null;
            float firstY = 0f;
            for (int i = 0; i < n; i++)
            {
                Collider c = Hits[i].collider;
                bool water = SurfaceSet.Contains(c);
                if ((!water && c.isTrigger) || IsIgnored(c, self) || Hits[i].distance >= first) continue;
                first = Hits[i].distance;
                firstCollider = c;
                firstY = Hits[i].point.y;
            }
            if (firstCollider == null || !SurfaceSet.Contains(firstCollider)) return false;   // 마른 땅

            float bed = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                Collider c = Hits[i].collider;
                if (c.isTrigger || SurfaceSet.Contains(c) || IsIgnored(c, self) || Hits[i].distance <= first) continue;
                bed = Mathf.Min(bed, Hits[i].distance);
            }
            return bed == float.MaxValue || bed - first > MonsterMaxDepth;   // 바닥이 안 보이면 아주 깊은 물
        }

        /// <summary>좀비가 from에서 to로 가면 마른 땅에서 깊은 물로 들어가는가 (이미 물에 있으면 나갈 수 있게 막지 않는다).</summary>
        public static bool BlocksMonsterStep(Vector3 from, Vector3 to, Transform self)
        {
            Vector3 d = to - from;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-8f) return false;
            return IsDeepForMonster(to, self) && !IsDeepForMonster(from, self);
        }
    }
}
