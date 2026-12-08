using UnityEngine;

namespace Combat
{
    /// <summary>
    /// 경찰 표식 아이콘 (경찰 고유 능력). 표식이 걸린 적의 머리 위에 과녁 모양 아이콘을 띄운다.
    ///  - 항상 카메라를 향한다 (어느 각도에서도 보임).
    ///  - 아이콘 둘레의 원이 표식 시간(2초) 동안 시계 방향으로 줄어들어, 언제 풀리는지 보인다.
    ///  - 표식이 붙는/다시 붙는 순간, 그리고 표식 추가 피해가 들어간 순간 "탁" 하고 커졌다가 줄어든다.
    ///  - 거리와 상관없이 화면에서 비슷한 크기로 보이게 카메라 거리에 맞춰 크기를 바꾼다.
    /// PoliceMarkVisual(몸 테두리 빛)이 Show/Flash/Hide 할 때 같이 불린다.
    /// </summary>
    [DisallowMultipleComponent]
    public class PoliceMarkIcon : MonoBehaviour
    {
        private static readonly Color IconColor = new Color(1f, 0.32f, 0.18f, 1f);     // 눈에 잘 띄는 주황빛 빨강
        private static readonly Color RingBackColor = new Color(0f, 0f, 0f, 0.45f);
        private const float ScreenSize = 0.055f;     // 카메라 거리 1m당 아이콘 크기 (화면에서 늘 비슷한 크기)
        private const float MinWorldSize = 0.55f;
        private const float PopSeconds = 0.22f;
        private const float PopScale = 1.65f;
        private const float RingRadius = 0.64f;
        private const int RingSegments = 48;

        private static Sprite s_Reticle;
        private static Material s_LineMaterial;

        private Transform _holder;
        private LineRenderer _ring, _ringBack;
        private float _until, _duration = 2f, _popTime = -10f, _headHeight = 2f;
        private bool _active;

        // ================================================================ 외부에서 부르는 함수

        public static void Show(Component target, float until)
        {
            PoliceMarkIcon icon = Get(target, true);
            if (icon != null) icon.Begin(until);
        }

        /// <summary>표식 추가 피해가 들어갔을 때 "탁".</summary>
        public static void Pulse(Component target)
        {
            PoliceMarkIcon icon = Get(target, false);
            if (icon != null && icon._active) icon._popTime = Time.time;
        }

        public static void Hide(Component target)
        {
            PoliceMarkIcon icon = Get(target, false);
            if (icon != null) icon.End();
        }

        private static PoliceMarkIcon Get(Component target, bool create)
        {
            if (target == null) return null;
            Damageable damageable = target.GetComponentInParent<Damageable>();
            GameObject root = damageable != null ? damageable.gameObject : target.gameObject;
            PoliceMarkIcon icon = root.GetComponent<PoliceMarkIcon>();
            if (icon == null && create) icon = root.AddComponent<PoliceMarkIcon>();
            return icon;
        }

        // ================================================================ 동작

        private void Begin(float until)
        {
            EnsureBuilt();
            _duration = Mathf.Max(0.1f, until - Time.time);   // 다시 맞으면 원이 다시 가득 찬다
            _until = until;
            _popTime = Time.time;
            _headHeight = MeasureHeadHeight();
            _active = true;
            _holder.gameObject.SetActive(true);
        }

        private void End()
        {
            _active = false;
            if (_holder != null) _holder.gameObject.SetActive(false);
        }

        private void OnDisable() { End(); }

        private void OnDestroy()
        {
            if (_holder != null) Destroy(_holder.gameObject);
        }

        private void LateUpdate()
        {
            if (!_active) return;
            float now = Time.time;
            if (now >= _until) { End(); return; }

            Camera cam = Camera.main;
            if (cam == null) return;

            Vector3 pos = transform.position + Vector3.up * _headHeight;
            _holder.position = pos;
            _holder.rotation = cam.transform.rotation;   // 항상 카메라를 향한다

            float distance = Vector3.Distance(cam.transform.position, pos);
            float size = Mathf.Max(MinWorldSize, distance * ScreenSize);
            float pop = 1f;
            float pt = (now - _popTime) / PopSeconds;
            if (pt >= 0f && pt < 1f) pop = Mathf.Lerp(PopScale, 1f, EaseOutBack(pt));
            _holder.localScale = Vector3.one * size * pop;

            // 남은 시간만큼 원 (위에서 시계 방향으로 줄어든다)
            float left01 = Mathf.Clamp01((_until - now) / _duration);
            SetArc(_ring, left01);
        }

        // ================================================================ 만들기

        private void EnsureBuilt()
        {
            if (_holder != null) return;
            var holderGo = new GameObject("PoliceMarkIcon");
            holderGo.hideFlags = HideFlags.DontSave;
            _holder = holderGo.transform;   // 몬스터 자식이 아니라 따로 (몬스터 크기/회전 영향 없이)

            var spriteGo = new GameObject("Reticle");
            spriteGo.transform.SetParent(_holder, false);
            var sr = spriteGo.AddComponent<SpriteRenderer>();
            sr.sprite = GetReticle();
            sr.color = IconColor;
            sr.sortingOrder = 500;

            _ringBack = MakeRing("RingBack", RingBackColor, 0.11f, 499);
            SetArc(_ringBack, 1f);
            _ring = MakeRing("Ring", IconColor, 0.08f, 501);
            holderGo.SetActive(false);
        }

        private LineRenderer MakeRing(string name, Color color, float width, int order)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_holder, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.alignment = LineAlignment.TransformZ;
            lr.widthMultiplier = width;
            lr.numCapVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.sharedMaterial = GetLineMaterial();
            lr.startColor = lr.endColor = color;
            lr.sortingOrder = order;
            lr.positionCount = 0;
            return lr;
        }

        private static void SetArc(LineRenderer lr, float fraction)
        {
            if (lr == null) return;
            int count = Mathf.Max(0, Mathf.CeilToInt(RingSegments * fraction)) + 1;
            if (fraction <= 0.001f) { lr.positionCount = 0; return; }
            lr.positionCount = count;
            for (int i = 0; i < count; i++)
            {
                float t = fraction * i / (count - 1);
                float angle = Mathf.PI * 0.5f - t * Mathf.PI * 2f;   // 12시에서 시계 방향
                lr.SetPosition(i, new Vector3(Mathf.Cos(angle) * RingRadius, Mathf.Sin(angle) * RingRadius, 0f));
            }
        }

        private float MeasureHeadHeight()
        {
            float top = float.MinValue;
            foreach (Renderer r in GetComponentsInChildren<Renderer>())
            {
                if (r == null || !r.enabled || r is LineRenderer || r is ParticleSystemRenderer || r is SpriteRenderer) continue;
                top = Mathf.Max(top, r.bounds.max.y);
            }
            if (top == float.MinValue) return 2f;
            return Mathf.Max(0.8f, top - transform.position.y + 0.55f);
        }

        private static Material GetLineMaterial()
        {
            if (s_LineMaterial != null) return s_LineMaterial;
            Shader shader = Shader.Find("Sprites/Default");
            s_LineMaterial = new Material(shader) { name = "PoliceMarkRing" };
            return s_LineMaterial;
        }

        /// <summary>과녁 모양 (흰색 + 검은 외곽선) — SpriteRenderer 색으로 칠한다.</summary>
        private static Sprite GetReticle()
        {
            if (s_Reticle != null) return s_Reticle;
            const int N = 128;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false) { name = "PoliceMarkReticle", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var px = new Color32[N * N];
            float c = (N - 1) * 0.5f;
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    float dx = x - c, dy = y - c;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    bool shape = Shape(dx, dy, d, 0f);
                    bool outline = !shape && Shape(dx, dy, d, 3.5f);
                    px[y * N + x] = shape ? new Color32(255, 255, 255, 255) : outline ? new Color32(20, 8, 6, 230) : new Color32(0, 0, 0, 0);
                }
            tex.SetPixels32(px);
            tex.Apply();
            s_Reticle = Sprite.Create(tex, new Rect(0, 0, N, N), new Vector2(0.5f, 0.5f), N);
            return s_Reticle;
        }

        // 바깥 고리 + 가운데 점 + 십자 눈금 4개 (grow = 외곽선 두께)
        private static bool Shape(float dx, float dy, float d, float grow)
        {
            if (Mathf.Abs(d - 40f) <= 6f + grow) return true;              // 바깥 고리
            if (d <= 8f + grow) return true;                                // 가운데 점
            bool vertical = Mathf.Abs(dx) <= 3.5f + grow && Mathf.Abs(dy) >= 16f - grow && Mathf.Abs(dy) <= 54f + grow;
            bool horizontal = Mathf.Abs(dy) <= 3.5f + grow && Mathf.Abs(dx) >= 16f - grow && Mathf.Abs(dx) <= 54f + grow;
            return vertical || horizontal;
        }

        private static float EaseOutBack(float t)
        {
            t = Mathf.Clamp01(t);
            const float c1 = 1.70158f, c3 = c1 + 1f;
            return 1f + c3 * Mathf.Pow(t - 1f, 3f) + c1 * Mathf.Pow(t - 1f, 2f);
        }
    }
}
