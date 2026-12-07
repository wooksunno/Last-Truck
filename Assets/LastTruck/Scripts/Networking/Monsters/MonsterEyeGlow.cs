using UnityEngine;

namespace LastTruck.Networking
{
    /// <summary>
    /// 좀비 눈이 빨갛게 빛난다 (모든 좀비, 모든 컴퓨터에서 각자 그린다 — 네트워크로 보내는 값 없음).
    ///  - 머리 뼈(Head)에 눈 두 개를 붙이고, 매 프레임 카메라를 보게 돌린다 (빛나는 점 + 번지는 빛, Resources/FX/LastTruckEyeGlow.shader).
    ///  - 멀리 있어도 보이게: 거리에 비례해 화면에서 일정 크기 이상으로 커진다.
    ///  - 죽으면 서서히 꺼지고, 몸이 꺼져 있으면(멀리서 숨김 등) 같이 숨는다.
    ///  - 눈 위치(머리 뼈 기준 위/앞/좌우 간격)는 처음 한 번 몸 방향 기준으로 잡고 머리 뼈에 붙인다 (머리를 돌리면 같이 돈다).
    /// NetworkMonster.Spawned()에서 붙인다.
    /// </summary>
    [DisallowMultipleComponent]
    public class MonsterEyeGlow : MonoBehaviour
    {
        #region 설정

        /// <summary>눈 색 (HDR: 1보다 크면 Bloom으로 더 번진다).</summary>
        public static Color EyeColor = new Color(4f, 0.22f, 0.1f, 1f);

        // 머리 뼈 위치 기준 오프셋 (몸 크기 1 기준, m) — Synty 좀비 머리에 맞춘 값
        private const float EyeUp = 0.11f;
        private const float EyeForward = 0.115f;
        private const float EyeHalfSpacing = 0.042f;

        private const float BaseSize = 0.16f;          // 가까이에서 눈 하나의 빛 크기(m)
        private const float SizePerMeter = 0.0065f;    // 멀리서도 보이게: 거리 1m마다 이만큼 이상 (≈ 화면에서 일정 크기)
        private const float MaxSize = 1.2f;
        private const float TowardCamera = 0.06f;      // 얼굴 면에 파묻히지 않게 카메라 쪽으로 살짝 당긴다
        private const float FadeSeconds = 0.6f;

        #endregion

        #region 상태

        private static Shader _shader;
        private static Material _material;
        private static Mesh _quad;

        private Transform _head;
        private Transform[] _eyes;
        private MeshRenderer[] _renderers;
        private MaterialPropertyBlock _mpb;
        private NetworkHealth _health;
        private Renderer _body;
        private float _fade = 1f;
        private int _bindDelay = 2;      // 애니메이션이 한두 프레임 돈 뒤 자리 잡기
        private bool _bound, _failed;
        private static readonly int FadeId = Shader.PropertyToID("_Fade");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        #endregion

        #region 생명주기

        private void Awake()
        {
            _health = GetComponent<NetworkHealth>();
        }

        private void OnDestroy()
        {
            if (_eyes == null) return;
            foreach (Transform eye in _eyes)
                if (eye != null) Destroy(eye.gameObject);
        }

        private void LateUpdate()
        {
            if (_failed) return;
            if (!_bound)
            {
                if (_bindDelay-- > 0) return;
                if (!Bind()) { _failed = true; return; }
            }

            // 죽으면 서서히 끈다
            bool dead = _health != null && _health.Object != null && _health.Object.IsValid && _health.IsDead;
            _fade = Mathf.MoveTowards(_fade, dead ? 0f : 1f, Time.deltaTime / FadeSeconds);

            if (_body == null || !_body.enabled || !_body.gameObject.activeInHierarchy) _body = FindBody();
            bool bodyShown = _body != null && _body.enabled && _body.gameObject.activeInHierarchy;
            bool show = bodyShown && _fade > 0.01f;

            Camera cam = Camera.main;
            for (int i = 0; i < _eyes.Length; i++)
            {
                if (_renderers[i].enabled != show) _renderers[i].enabled = show;
                if (!show || cam == null) continue;
                Transform eye = _eyes[i];
                Vector3 anchor = eye.parent.TransformPoint(_localAnchor[i]);
                Vector3 toCam = cam.transform.position - anchor;
                float dist = toCam.magnitude;
                Vector3 dir = dist > 0.001f ? toCam / dist : -cam.transform.forward;
                eye.position = anchor + dir * TowardCamera * _scale;
                eye.rotation = Quaternion.LookRotation(-dir, cam.transform.up);
                float size = Mathf.Min(MaxSize, Mathf.Max(BaseSize * _scale, dist * SizePerMeter));
                eye.localScale = Vector3.one;
                Vector3 lossy = eye.parent.lossyScale;
                float parentScale = Mathf.Max(0.0001f, Mathf.Abs(lossy.x));
                eye.localScale = Vector3.one * (size / parentScale);
            }
            if (show)
            {
                _mpb.SetFloat(FadeId, _fade);
                _mpb.SetColor(ColorId, EyeColor);
                foreach (MeshRenderer r in _renderers) r.SetPropertyBlock(_mpb);
            }
        }

        #endregion

        #region 만들기

        private Vector3[] _localAnchor;
        private float _scale = 1f;

        private bool Bind()
        {
            if (!EnsureShared()) return false;
            _head = FindHead();
            if (_head == null) return false;
            _body = FindBody();

            _scale = Mathf.Max(0.2f, transform.lossyScale.y);
            Vector3 up = transform.up, forward = transform.forward, right = transform.right;
            Vector3 center = _head.position + (up * EyeUp + forward * EyeForward) * _scale;

            _eyes = new Transform[2];
            _renderers = new MeshRenderer[2];
            _localAnchor = new Vector3[2];
            _mpb = new MaterialPropertyBlock();
            for (int i = 0; i < 2; i++)
            {
                Vector3 world = center + right * (i == 0 ? -EyeHalfSpacing : EyeHalfSpacing) * _scale;
                var go = new GameObject(i == 0 ? "EyeGlow_L" : "EyeGlow_R");
                go.layer = gameObject.layer;
                go.transform.SetParent(_head, false);
                _localAnchor[i] = _head.InverseTransformPoint(world);
                go.transform.position = world;
                go.AddComponent<MeshFilter>().sharedMesh = _quad;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _material;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                _eyes[i] = go.transform;
                _renderers[i] = mr;
            }
            _bound = true;
            return true;
        }

        private Transform FindHead()
        {
            Animator animator = GetComponentInChildren<Animator>();
            if (animator != null && animator.isHuman)
            {
                Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
                if (head != null) return head;
            }
            // 사람형 아바타가 아니면 이름으로 찾는다
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
            {
                string n = t.name.ToLowerInvariant();
                if (n == "head" || n.EndsWith(":head") || n.EndsWith("_head") || n.EndsWith(" head")) return t;
            }
            return null;
        }

        private Renderer FindBody()
        {
            Renderer fallback = null;
            foreach (SkinnedMeshRenderer r in GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                if (r == null || !r.enabled) continue;
                if (r.name.StartsWith("Zombie_")) return r;
                if (fallback == null) fallback = r;
            }
            return fallback;
        }

        private static bool EnsureShared()
        {
            if (_material != null && _quad != null) return true;
            if (_shader == null) _shader = Resources.Load<Shader>("FX/LastTruckEyeGlow");
            if (_shader == null) _shader = Shader.Find("LastTruck/EyeGlow");
            if (_shader == null)
            {
                Debug.LogWarning("[MonsterEyeGlow] 눈 빛 셰이더(Resources/FX/LastTruckEyeGlow)를 찾지 못했습니다.");
                return false;
            }
            if (_material == null)
            {
                _material = new Material(_shader) { name = "ZombieEyeGlow (runtime)", enableInstancing = true };
                _material.SetColor(ColorId, EyeColor);
            }
            if (_quad == null)
            {
                _quad = new Mesh { name = "EyeGlowQuad" };
                _quad.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f) };
                _quad.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
                _quad.triangles = new[] { 0, 2, 1, 0, 3, 2 };
                _quad.RecalculateBounds();
                _quad.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
            }
            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _material = null;
            _quad = null;
            _shader = null;
        }

        #endregion
    }
}
