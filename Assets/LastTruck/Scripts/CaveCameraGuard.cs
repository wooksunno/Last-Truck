using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LastTruck
{
    /// <summary>
    /// 동굴·절벽에서 카메라를 돌릴 때 벽 뒤가 비쳐 보이지 않게 한다.
    ///  - 원래 카메라는 가까운 면 1m 안쪽을 잘라 냈다(Near Clip) → 벽에 붙으면 벽이 잘려 뒤가 보였다. 0.1m로 줄인다.
    ///  - 채석장/지하 벽은 카메라 충돌 레이어가 아니어서 카메라가 벽 속으로 들어갔다. 게다가 가려져도 1초 뒤에야 반응했다.
    ///    → 캐릭터에서 카메라까지 구를 쏴서, 벽이 있으면 그 앞으로 바로 당긴다 (되돌아갈 때만 부드럽게).
    ///  - 너무 가까이 당겨져 머리 속이 보일 때는 내 캐릭터를 잠깐 숨긴다 (내 화면에서만).
    /// 씬이 열리면 3인칭 가상 카메라에 저절로 붙는다. 씬에 따로 넣을 것이 없다.
    /// </summary>
    public class CaveCameraGuard : CinemachineExtension
    {
        private const float NearClip = 0.1f;
        private const float Radius = 0.28f;            // 벽에서 떨어져 있을 거리 (가까운 면의 모서리보다 커야 벽이 안 잘린다)
        private const float PivotHeight = 1.3f;        // 카메라가 도는 중심 높이 (CinemachineOrbitalFollow의 Target Offset)
        private const float MinDistance = 0.35f;
        private const float ReturnSpeed = 7f;          // 벽에서 벗어났을 때 원래 거리로 돌아가는 속도 (m/s)
        private const float UndergroundY = -2.5f;      // 이보다 아래는 동굴 → 큰 물체는 모두 벽으로 본다
        private const float MinWallSize = 3.5f;        // 이보다 작은 것(자갈, 횃불)은 카메라를 막지 않는다

        private static readonly string[] NotWall = { "Tree", "Vine", "Plant", "Mushroom", "Torch", "Fence", "Rail", "Cart", "Barrow", "Support", "Blocker" };
        private static readonly string[] AlwaysWall = { "Cave", "Shell_", "Mountain", "Cliff" };
        private const int StoneLayers = (1 << 6) | (1 << 8);   // Stone, TerrainStone (원래 카메라 충돌 레이어)

        private enum Kind : byte { No, Underground, Always }

        private readonly Dictionary<int, Kind> _kinds = new Dictionary<int, Kind>();
        private readonly RaycastHit[] _hits = new RaycastHit[48];
        private float _distance = float.PositiveInfinity;

        private readonly List<Renderer> _hidden = new List<Renderer>();
        private float _nextHideScan;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            Attach();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => Attach();

        private static void Attach()
        {
            foreach (CameraTargetSmoother rig in FindObjectsByType<CameraTargetSmoother>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (rig.GetComponent<CaveCameraGuard>() == null) rig.gameObject.AddComponent<CaveCameraGuard>();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            var cam = GetComponent<CinemachineCamera>();
            if (cam != null) cam.Lens.NearClipPlane = NearClip;
        }

        private void OnDisable() => ShowPlayer();

        protected override void PostPipelineStageCallback(
            CinemachineVirtualCameraBase vcam, CinemachineCore.Stage stage, ref CameraState state, float deltaTime)
        {
            if (stage != CinemachineCore.Stage.Finalize || vcam.Follow == null) return;

            Vector3 pivot = vcam.Follow.position + Vector3.up * PivotHeight;
            Vector3 toCam = state.GetCorrectedPosition() - pivot;
            float full = toCam.magnitude;
            if (full < MinDistance) return;
            Vector3 dir = toCam / full;

            float free = FreeDistance(pivot, dir, full, vcam.Follow.position.y < UndergroundY);

            // 당길 때는 바로(벽 속을 한 순간도 보여 주지 않는다), 돌아갈 때는 부드럽게
            if (free <= _distance || deltaTime < 0f) _distance = free;
            else _distance = Mathf.MoveTowards(_distance, free, ReturnSpeed * Mathf.Max(0f, deltaTime));
            if (_distance >= full - 0.001f) { _distance = full; return; }

            state.PositionCorrection += dir * (_distance - full);
        }

        private float FreeDistance(Vector3 pivot, Vector3 dir, float full, bool underground)
        {
            float best = full;
            int n = Physics.SphereCastNonAlloc(pivot, Radius, dir, _hits, full, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                if (_hits[i].distance <= 0f) continue;   // 처음부터 겹쳐 있던 것 (거리 0)은 아래 가는 레이가 잡는다
                if (_hits[i].distance < best && IsWall(_hits[i].collider, underground)) best = _hits[i].distance;
            }
            n = Physics.RaycastNonAlloc(pivot, dir, _hits, full + Radius, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                float d = _hits[i].distance - Radius;
                if (d < best && IsWall(_hits[i].collider, underground)) best = d;
            }
            return Mathf.Max(MinDistance, best);
        }

        private bool IsWall(Collider c, bool underground)
        {
            int id = c.GetInstanceID();
            if (!_kinds.TryGetValue(id, out Kind kind)) _kinds[id] = kind = Classify(c);
            return kind == Kind.Always || (kind == Kind.Underground && underground);
        }

        private static Kind Classify(Collider c)
        {
            if (c is CharacterController || c.attachedRigidbody != null) return Kind.No;          // 사람, 몬스터, 트럭, 굴러다니는 것
            if (c.GetComponentInParent<Combat.Damageable>() != null) return Kind.No;
            if (WaterSurfaces.IsWater(c)) return Kind.No;
            if (c.GetComponentInChildren<Renderer>(true) == null) return Kind.No;                 // 보이지 않는 벽

            string n = c.name;
            foreach (string word in NotWall) if (n.Contains(word)) return Kind.No;
            if (c.bounds.size.magnitude < MinWallSize) return Kind.No;
            foreach (string word in AlwaysWall) if (n.Contains(word)) return Kind.Always;
            return (StoneLayers & (1 << c.gameObject.layer)) != 0 ? Kind.Always : Kind.Underground;
        }

        // ---------------------------------------------------------------- 카메라가 머리에 붙으면 내 캐릭터 숨기기

        private void LateUpdate()
        {
            Networking.NetworkPlayer me = Networking.NetworkPlayer.Local;
            Camera cam = Camera.main;
            if (me == null || cam == null) { ShowPlayer(); return; }

            float d = Vector3.Distance(cam.transform.position, me.transform.position + Vector3.up * 1.15f);
            if (d > (_hidden.Count > 0 ? 1.55f : 1.35f)) { ShowPlayer(); return; }
            if (Time.unscaledTime < _nextHideScan) return;
            _nextHideScan = Time.unscaledTime + 0.15f;
            foreach (Renderer r in me.GetComponentsInChildren<Renderer>())
                if (!r.forceRenderingOff) { r.forceRenderingOff = true; _hidden.Add(r); }
        }

        private void ShowPlayer()
        {
            if (_hidden.Count == 0) return;
            foreach (Renderer r in _hidden) if (r != null) r.forceRenderingOff = false;
            _hidden.Clear();
        }
    }
}
