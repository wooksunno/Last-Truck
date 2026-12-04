using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 폐허 마을 안 헬기 착륙장 (최종 엔딩 장소). 장면에 놓아 두는 물체라 멀티플레이에서도 모두 같은 자리에 있다.
    ///  - 바닥의 H 표시 + 테두리 등 + 하늘로 솟는 빛기둥(멀리서도 어디로 가야 하는지 보인다).
    ///  - 구조 무전기를 든 사람이 이 안(Radius)에 서 있으면 헬기를 부를 수 있다 (RescueDirector).
    ///  - 에디터 도구(RescueEndingSetup)가 다리/마을의 잠복 좀비 자리와, 헬기를 기다리는 동안 몰려올 자리를 넣어 둔다.
    /// </summary>
    public class RescueZone : MonoBehaviour
    {
        public const float Radius = 11f;
        /// <summary>방어선 반경: 헬기를 기다리는 동안 이 안에 살아 있는 사람이 없으면 카운트다운이 멈춘다 (빨간 표지로 표시).</summary>
        public const float HoldRadius = 24f;
        private const int PostCount = 18;

        public static RescueZone Instance { get; private set; }

        [Tooltip("다리와 마을 골목에 미리 깔려 있는 잠복 좀비 자리 (가까이 가면 깨어난다).")]
        public Vector3[] lurkerSpots = new Vector3[0];
        [Tooltip("헬기를 기다리는 동안 좀비가 쏟아져 나오는 자리 (착륙장에서 35~65m).")]
        public Vector3[] siegeSpawns = new Vector3[0];
        [Tooltip("다리 시작점 (본토 쪽). 플레이어가 이 근처에 오면 마을 좀비를 깔아 둔다.")]
        public Vector3 bridgeStart;
        [Tooltip("헬기가 날아오는 방향 (착륙장 기준, 수평).")]
        public Vector3 approachDirection = new Vector3(1f, 0f, 0.6f);

        private Renderer _beam, _ring;
        private Renderer[] _lamps = new Renderer[0];
        private Light _light;
        private bool _built;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Instance = null; }

        private void Awake()
        {
            Instance = this;
            Build();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // ---------------------------------------------------------------- 모습

        private void Build()
        {
            if (_built) return;
            _built = true;

            Material concrete = Lit(new Color(0.32f, 0.33f, 0.35f), Color.black);
            Material yellow = Lit(new Color(0.95f, 0.75f, 0.2f), new Color(0.25f, 0.18f, 0.02f));
            Material white = Lit(new Color(0.92f, 0.92f, 0.9f), new Color(0.1f, 0.1f, 0.1f));

            // 착륙판: 노란 테두리 원 위에 어두운 원, 가운데 흰 H
            Prim(PrimitiveType.Cylinder, "PadRing", new Vector3(0f, 0.06f, 0f), new Vector3(Radius * 1.8f, 0.06f, Radius * 1.8f), yellow, false);
            Prim(PrimitiveType.Cylinder, "Pad", new Vector3(0f, 0.1f, 0f), new Vector3(Radius * 1.62f, 0.06f, Radius * 1.62f), concrete, false);
            Prim(PrimitiveType.Cube, "H_L", new Vector3(-2.6f, 0.17f, 0f), new Vector3(1.3f, 0.04f, 7.5f), white, false);
            Prim(PrimitiveType.Cube, "H_R", new Vector3(2.6f, 0.17f, 0f), new Vector3(1.3f, 0.04f, 7.5f), white, false);
            Prim(PrimitiveType.Cube, "H_M", new Vector3(0f, 0.17f, 0f), new Vector3(4f, 0.04f, 1.3f), white, false);

            // 테두리 등 8개 (불렀을 때 깜빡인다)
            var lamps = new System.Collections.Generic.List<Renderer>();
            for (int i = 0; i < 8; i++)
            {
                float a = i * Mathf.PI * 2f / 8f;
                Vector3 p = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (Radius * 0.9f) + Vector3.up * 0.35f;
                Transform lamp = Prim(PrimitiveType.Sphere, "Lamp", p, Vector3.one * 0.55f, Lit(new Color(1f, 0.4f, 0.2f), new Color(1f, 0.4f, 0.2f)), false);
                lamps.Add(lamp.GetComponent<Renderer>());
            }
            _lamps = lamps.ToArray();

            // 구역 표시 (이 안에 있어야 부르고 탈 수 있다)
            _ring = Prim(PrimitiveType.Cylinder, "Zone", new Vector3(0f, 0.2f, 0f), new Vector3(Radius * 2f, 0.01f, Radius * 2f), Glow(new Color(1f, 0.7f, 0.25f, 0.08f)), false).GetComponent<Renderer>();

            // 하늘로 솟는 빛기둥: 다리와 마을 어디서든 착륙장 위치가 보인다
            _beam = Prim(PrimitiveType.Cylinder, "Beam", new Vector3(0f, 60f, 0f), new Vector3(2.6f, 60f, 2.6f), Glow(new Color(1f, 0.72f, 0.3f, 0.14f)), false).GetComponent<Renderer>();

            var lightGo = new GameObject("PadLight");
            lightGo.transform.SetParent(transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 4f, 0f);
            _light = lightGo.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.range = 26f;
            _light.intensity = 1.5f;
            _light.color = new Color(1f, 0.7f, 0.35f);
            _light.shadows = LightShadows.None;

            BuildPerimeter();
        }

        /// <summary>
        /// 방어선 표지: 반경 HoldRadius 둘레에 경고등 달린 말뚝 + 땅에 붉은 띠. 헬기를 부르면 켜진다.
        /// 땅 높이에 맞춰 세운다. 그 자리가 건물에 걸리면 착륙장 쪽으로 1m씩 당겨 빈 땅을 찾는다
        /// (착륙장에서 보이는 자리만. 판정 반경보다 바깥으로는 내보내지 않아 표지 안쪽은 언제나 방어선 안이다).
        /// </summary>
        private void BuildPerimeter()
        {
            _buildRoot = transform;   // 아직 지워지지 않은(Destroy는 프레임 끝) 착륙장 도형의 충돌체는 무시
            var postMat = Lit(new Color(0.2f, 0.2f, 0.22f), Color.black);
            var stripeMat = Lit(new Color(0.85f, 0.18f, 0.12f), new Color(0.3f, 0.04f, 0.02f));
            var posts = new System.Collections.Generic.List<Renderer>();
            var lampMats = new System.Collections.Generic.List<Renderer>();
            Vector3 c = transform.position;
            for (int i = 0; i < PostCount; i++)
            {
                float a = i * Mathf.PI * 2f / PostCount;
                Vector3 dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                if (!FindPostSpot(c, dir, out Vector3 spot)) continue;

                var post = new GameObject("DefensePost");
                post.transform.SetParent(transform, false);
                post.transform.position = spot;
                post.transform.rotation = Quaternion.LookRotation(dir);
                PrimUnder(post.transform, PrimitiveType.Cylinder, new Vector3(0f, 0.7f, 0f), new Vector3(0.14f, 0.7f, 0.14f), postMat);
                PrimUnder(post.transform, PrimitiveType.Cube, new Vector3(0f, 1.05f, 0f), new Vector3(0.18f, 0.22f, 0.18f), stripeMat);
                Renderer lamp = PrimUnder(post.transform, PrimitiveType.Sphere, new Vector3(0f, 1.52f, 0f), Vector3.one * 0.3f,
                                          Lit(new Color(1f, 0.2f, 0.15f), new Color(1f, 0.2f, 0.1f)));
                lampMats.Add(lamp);
                // 땅에 그은 붉은 띠 (방어선이 어디인지 바닥에서도 읽히게). 옆에 벽이 있으면 그만큼 짧게.
                float r = Flat(spot, c);
                float half = r * Mathf.PI / PostCount * 0.55f;
                Vector3 side = post.transform.right;
                Vector3 low = spot + Vector3.up * 0.3f;
                if (Physics.Raycast(low, side, out RaycastHit hr, half, ~0, QueryTriggerInteraction.Ignore)) half = Mathf.Min(half, hr.distance - 0.2f);
                if (Physics.Raycast(low, -side, out RaycastHit hl, half, ~0, QueryTriggerInteraction.Ignore)) half = Mathf.Min(half, hl.distance - 0.2f);
                half = Mathf.Max(half, 0.3f);
                Renderer band = PrimUnder(post.transform, PrimitiveType.Cube, new Vector3(0f, 0.04f, 0f),
                                          new Vector3(half * 2f, 0.04f, 0.35f), Glow(new Color(1f, 0.22f, 0.15f, 0.5f)));
                posts.Add(band);   // 말뚝 방향(LookRotation)의 오른쪽 = 원의 접선이라 띠가 둘레를 따라 놓인다
            }
            _postLamps = lampMats.ToArray();
            _postBands = posts.ToArray();
            SetPerimeterVisible(false);
        }

        /// <summary>dir 방향으로 HoldRadius부터 안쪽으로 1m씩 당기며 말뚝을 세울 빈 땅을 찾는다.</summary>
        private static bool FindPostSpot(Vector3 c, Vector3 dir, out Vector3 spot)
        {
            spot = Vector3.zero;
            Vector3 eye = c + Vector3.up * 1.6f;
            for (float r = HoldRadius; r >= Radius + 3f; r -= 1f)
            {
                Vector3 top = c + dir * r + Vector3.up * 30f;
                if (!Physics.Raycast(top, Vector3.down, out RaycastHit hit, 60f, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (Mathf.Abs(hit.point.y - c.y) > 2.5f || hit.normal.y < 0.7f) continue;   // 건물 지붕/벽 위
                // 말뚝이 들어갈 자리에 벽/소품이 없나 (땅은 빼고)
                bool blocked = false;
                foreach (Collider col in Physics.OverlapCapsule(hit.point + Vector3.up * 0.5f, hit.point + Vector3.up * 1.7f, 0.45f, ~0, QueryTriggerInteraction.Ignore))
                    if (col != hit.collider && !col.transform.IsChildOf(_buildRoot)) { blocked = true; break; }
                if (blocked) continue;
                // 착륙장에서 보이는 자리인가 (사이에 벽이 있으면 안 보인다)
                Vector3 lampPos = hit.point + Vector3.up * 1.3f;
                if (Physics.Linecast(eye, lampPos, out RaycastHit los, ~0, QueryTriggerInteraction.Ignore) && !los.collider.transform.IsChildOf(_buildRoot)
                    && Vector3.Distance(los.point, lampPos) > 0.6f) continue;
                spot = hit.point;
                return true;
            }
            return false;
        }

        private static Transform _buildRoot;
        private static float Flat(Vector3 a, Vector3 b) { a.y = 0f; b.y = 0f; return Vector3.Distance(a, b); }

        private Renderer[] _postLamps = new Renderer[0];
        private Renderer[] _postBands = new Renderer[0];
        private bool _perimeterShown = true;

        private void SetPerimeterVisible(bool on)
        {
            if (_perimeterShown == on) return;
            _perimeterShown = on;
            foreach (Renderer r in _postLamps) if (r != null) r.transform.parent.gameObject.SetActive(on);
        }

        private Renderer PrimUnder(Transform parent, PrimitiveType type, Vector3 localPos, Vector3 scale, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            var col = go.GetComponent<Collider>(); if (col != null) Destroy(col);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return r;
        }

        private void Update()
        {
            int state = RescueDirector.State;
            float t = Time.time;
            bool calling = state == 1 || state == 2;
            bool landed = state == 3;

            Color c = landed ? new Color(0.35f, 1f, 0.55f) : calling ? new Color(1f, 0.35f, 0.22f) : new Color(1f, 0.72f, 0.3f);
            float pulse = calling ? 0.5f + 0.5f * Mathf.Sin(t * 7f) : 0.75f + 0.25f * Mathf.Sin(t * 1.6f);

            if (_beam != null) { Color bc = c; bc.a = (calling ? 0.2f : 0.12f) + 0.05f * pulse; _beam.sharedMaterial.color = bc; }
            if (_ring != null) { Color rc = c; rc.a = 0.06f + 0.08f * pulse; _ring.sharedMaterial.color = rc; }
            if (_light != null) { _light.color = c; _light.intensity = 1.2f + 1.6f * pulse; }
            for (int i = 0; i < _lamps.Length; i++)
            {
                Renderer r = _lamps[i];
                if (r == null) continue;
                // 부르는 중에는 돌아가며 깜빡 (활주로 등처럼)
                float on = calling ? (Mathf.Repeat(t * 6f - i, 8f) < 1.2f ? 1f : 0.15f) : 0.6f;
                r.sharedMaterial.SetColor("_EmissionColor", c * (0.3f + 2.4f * on));
            }

            // 방어선: 부르면 켜진다. 비면 빠르게 번쩍인다.
            SetPerimeterVisible(calling);
            if (calling)
            {
                bool held = RescueDirector.DefenseHeld();
                float speed = held ? 2.2f : 9f;
                for (int i = 0; i < _postLamps.Length; i++)
                {
                    float on = 0.5f + 0.5f * Mathf.Sin(t * speed + i * 0.7f);
                    if (_postLamps[i] != null) _postLamps[i].sharedMaterial.SetColor("_EmissionColor", new Color(1f, 0.18f, 0.1f) * (0.4f + (held ? 1.6f : 3.2f) * on));
                    if (i < _postBands.Length && _postBands[i] != null) _postBands[i].sharedMaterial.color = new Color(1f, 0.22f, 0.15f, (held ? 0.3f : 0.45f) + 0.3f * on);
                }
            }
        }

        private static Material _softParticle;

        /// <summary>
        /// 연기/먼지용 재질: 가장자리가 부드럽게 사라지는 둥근 점 (텍스처 없이 쓰면 네모 판으로 보인다).
        /// 코드로 텍스처를 만들어 반투명(Sprites/Default, 정점 색 사용)으로 그린다.
        /// </summary>
        internal static Material SoftParticle()
        {
            if (_softParticle != null) return _softParticle;
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "SoftPuff" };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    // 조금 울퉁불퉁한 가장자리 (연기 덩어리 느낌)
                    float wob = 0.08f * Mathf.Sin(Mathf.Atan2(dy, dx) * 5f) + 0.05f * Mathf.Sin(Mathf.Atan2(dy, dx) * 9f + 1.3f);
                    float a = Mathf.Clamp01(1f - d / (0.92f + wob));
                    a = a * a * (3f - 2f * a);
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Particles/Unlit");
            _softParticle = new Material(sh) { color = Color.white, mainTexture = tex, name = "SoftPuff" };
            if (_softParticle.HasProperty("_BaseMap")) _softParticle.SetTexture("_BaseMap", tex);
            return _softParticle;
        }

        // ---------------------------------------------------------------- 도형 / 재질

        private Transform Prim(PrimitiveType type, string name, Vector3 localPos, Vector3 scale, Material mat, bool keepCollider)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            if (!keepCollider) { var col = go.GetComponent<Collider>(); if (col != null) Destroy(col); }
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go.transform;
        }

        internal static Material Lit(Color baseColor, Color emission)
        {
            // 맵과 같은 툰 셰이더 (URP Lit은 기본 매끈함 때문에 하늘이 비쳐 청록색으로 번쩍였다)
            Shader shader = Shader.Find("LastTruck/ToonWorld") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var m = new Material(shader);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", baseColor);
            m.color = baseColor;
            foreach (string weather in new[] { "_Weathering", "_CamoStrength", "_ChipAmount", "_MudStrength", "_DustStrength", "_StreakStrength", "_Grain", "_Smoothness", "_Metallic" })
                if (m.HasProperty(weather)) m.SetFloat(weather, 0f);
            if (m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission);
            }
            return m;
        }

        internal static Material Glow(Color c)
        {
            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            return new Material(shader) { color = c };
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = new Color(1f, 0.7f, 0.2f, 0.8f);
            Gizmos.DrawWireSphere(transform.position, Radius);
            Gizmos.color = new Color(1f, 0.2f, 0.15f, 0.8f);
            Gizmos.DrawWireSphere(transform.position, HoldRadius);
            Gizmos.color = Color.red;
            if (lurkerSpots != null) foreach (Vector3 p in lurkerSpots) Gizmos.DrawWireCube(p + Vector3.up, Vector3.one * 1.2f);
            Gizmos.color = Color.magenta;
            if (siegeSpawns != null) foreach (Vector3 p in siegeSpawns) Gizmos.DrawWireSphere(p + Vector3.up, 0.8f);
        }
    }
}
