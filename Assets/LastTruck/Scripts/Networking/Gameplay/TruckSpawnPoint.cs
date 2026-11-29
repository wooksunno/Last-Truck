using UnityEngine;
using UnityEngine.AI;

namespace LastTruck.Networking
{
    /// <summary>
    /// 트럭 시작 위치 (프리팹: Multiplayer/Prefabs/SpawnPoints/TruckSpawnPoint).
    ///  - 맵 씬에 놓고 위치/방향(파란 화살표 = 트럭 앞)만 맞춘다. 씬 뷰에 트럭 크기 박스로 보인다.
    ///  - 씬이 시작되면 모든 컴퓨터에서 씬의 트럭을 이 위치/방향으로 옮긴 뒤 스스로 지워진다
    ///    (트럭은 씬 오브젝트라 모두 같은 자리로 옮겨지고, 그 뒤 위치는 NetworkTruck이 동기화).
    ///  - 높이는 바닥에 맞춘다 (바퀴 밑이 바닥에 닿게).
    ///
    /// 무작위 시작 (randomStart): 매 게임 시작 지역(주황 박스) 안에서 트럭 자리를 새로 고르고,
    /// 플레이어 스폰 범위(PlayerSpawnPoint)도 원래 놓인 것처럼 트럭 옆으로 같이 옮긴다.
    ///  - 고르는 조건: 시작 지역 바닥(Ground 태그)이고, 물/강바닥/바위/레일/언덕 위가 아니고, 평평하고,
    ///    트럭 자리와 앞쪽(출발할 공간), 플레이어 자리에 나무·바위가 없고, 원래 시작 자리까지 걸어서 이어져 있을 것 (섬에 갇히지 않게).
    ///  - 멀티플레이: 맵 시드(NetworkMapSeed)로 고르므로 모든 컴퓨터가 같은 자리를 고른다. 시드를 못 받으면 원래 자리.
    ///  - 싱글플레이: 매번 다른 자리.
    ///  - 맞는 자리를 못 찾으면 원래 놓인 자리 그대로.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public class TruckSpawnPoint : MonoBehaviour
    {
        [Tooltip("씬 뷰에 그릴 트럭 크기 (m, 표시용).")]
        [SerializeField] private Vector3 previewSize = new Vector3(3f, 2.5f, 6f);

        [Header("무작위 시작")]
        [Tooltip("켜면 매 게임 시작 지역 안 무작위 자리에서 트럭과 플레이어가 같이 시작한다.")]
        [SerializeField] private bool randomStart = true;
        [Tooltip("무작위로 고를 시작 지역 (월드 좌표 가운데, y는 무시).")]
        [SerializeField] private Vector3 areaCenter = new Vector3(12.5f, 0f, 5f);
        [Tooltip("시작 지역 크기 (x, z만 쓴다).")]
        [SerializeField] private Vector3 areaSize = new Vector3(215f, 0f, 180f);
        [Tooltip("원래 시작 자리 바닥 높이보다 이만큼 낮은/높은 곳까지만 (언덕 위·구덩이 제외).")]
        [SerializeField] private float maxHeightBelow = 2f;
        [SerializeField] private float maxHeightAbove = 2.5f;

        // 트럭 자리 검사 크기 (트럭 3×6m + 여유, 앞쪽으로 출발할 공간 4m)
        private const float TruckHalfWidth = 2f;
        private const float TruckHalfLength = 3.4f;
        private const float FrontRoom = 4f;
        private const int Attempts = 400;

        private void Awake()
        {
            if (randomStart) TryRandomize();
            MoveTruck();
            Destroy(gameObject);
        }

        #region 무작위 시작 자리

        private void TryRandomize()
        {
            System.Random rng;
            if (GameLauncher.IsOnlineSession)
            {
                if (!NetworkMapSeed.TryGetSeed(out int seed)) return;   // 모두 같은 자리여야 하므로 시드가 없으면 원래 자리
                rng = new System.Random(unchecked(seed * 31 + 0x7A11));
            }
            else rng = new System.Random(System.Environment.TickCount);

            TruckInformation info = FindFirstObjectByType<TruckInformation>();
            PlayerSpawnPoint players = FindFirstObjectByType<PlayerSpawnPoint>();
            Transform truckRoot = info != null ? (info.GetComponentInParent<Rigidbody>() != null ? info.GetComponentInParent<Rigidbody>().transform : info.transform) : null;

            Vector3 home = transform.position;
            if (!GroundAt(home, home.y, truckRoot, out float baseY, out _)) baseY = home.y;

            // 플레이어 범위가 트럭 기준으로 어디에 놓여 있었는지 (트럭 방향 기준 오프셋) → 새 자리에서도 같은 모양으로
            Quaternion homeRot = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            Vector3 playerLocal = players != null ? Quaternion.Inverse(homeRot) * Flat(players.transform.position - home) : new Vector3(6f, 0f, 0f);
            float playerYawOffset = players != null ? Mathf.DeltaAngle(transform.eulerAngles.y, players.transform.eulerAngles.y) : 0f;

            NavMeshHit homeNav = default;
            bool useNav = EnsureNavMesh() && NavMesh.SamplePosition(home, out homeNav, 4f, NavMesh.AllAreas);
            Vector3 homeNavPos = useNav ? homeNav.position : home;
            var path = new NavMeshPath();

            Vector3 half = areaSize * 0.5f;
            for (int i = 0; i < Attempts; i++)
            {
                float x = areaCenter.x + (float)(rng.NextDouble() * 2 - 1) * half.x;
                float z = areaCenter.z + (float)(rng.NextDouble() * 2 - 1) * half.z;
                float yaw = (float)rng.NextDouble() * 360f;
                Quaternion rot = Quaternion.Euler(0f, yaw, 0f);

                Vector3 spot = new Vector3(x, baseY, z);
                if (!GroundAt(spot, baseY, truckRoot, out float y, out Vector3 normal)) continue;
                if (y < baseY - maxHeightBelow || y > baseY + maxHeightAbove) continue;
                if (Vector3.Angle(normal, Vector3.up) > 12f) continue;
                spot.y = y;

                if (!FlatFootprint(spot, rot, truckRoot)) continue;
                if (!Clear(spot + rot * new Vector3(0f, 1.7f, FrontRoom * 0.5f), new Vector3(TruckHalfWidth, 1.1f, TruckHalfLength + FrontRoom * 0.5f), rot, truckRoot)) continue;

                // 플레이어 자리: 원래 모양대로, 막혀 있으면 반대쪽
                Vector3 playerSpot = Vector3.zero;
                bool playerOk = false;
                for (int side = 0; side < 2 && !playerOk; side++)
                {
                    Vector3 local = side == 0 ? playerLocal : new Vector3(-playerLocal.x, 0f, playerLocal.z);
                    Vector3 p = spot + rot * local;
                    if (!GroundAt(p, y, truckRoot, out float py, out _) || Mathf.Abs(py - y) > 1f) continue;
                    p.y = py;
                    if (!Clear(p + Vector3.up * 1.2f, new Vector3(2.6f, 0.8f, 2.6f), rot, truckRoot)) continue;
                    playerSpot = p;
                    playerOk = true;
                }
                if (!playerOk) continue;

                // 원래 시작 자리까지 걸어서 이어져 있어야 한다 (강/바위로 막힌 섬 제외)
                if (useNav)
                {
                    if (!NavMesh.SamplePosition(playerSpot, out NavMeshHit pn, 2.5f, NavMesh.AllAreas)) continue;
                    if (!NavMesh.CalculatePath(pn.position, homeNavPos, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete) continue;
                }

                transform.SetPositionAndRotation(spot, rot);
                if (players != null)
                    players.transform.SetPositionAndRotation(playerSpot, Quaternion.Euler(0f, yaw + playerYawOffset, 0f));
                Debug.Log("[TruckSpawnPoint] 무작위 시작 자리: " + spot.ToString("F1") + " 방향 " + yaw.ToString("0") + "° (" + (i + 1) + "번째 후보)");
                return;
            }
            Debug.LogWarning("[TruckSpawnPoint] 무작위 시작 자리를 찾지 못해 원래 자리에서 시작합니다.");
        }

        /// <summary>트럭 네 모서리 바닥이 모두 Ground이고 높이 차이가 작은가.</summary>
        private static bool FlatFootprint(Vector3 center, Quaternion rot, Transform ignore)
        {
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 corner = center + rot * new Vector3(sx * TruckHalfWidth * 0.8f, 0f, sz * TruckHalfLength);
                if (!GroundAt(corner, center.y, ignore, out float cy, out _)) return false;
                if (Mathf.Abs(cy - center.y) > 0.6f) return false;
            }
            return true;
        }

        /// <summary>상자 안에 나무·바위·레일 같은 막는 것이 없는가 (바닥, 트리거, 트럭 자신, 아주 작은 돌멩이/풀은 무시).</summary>
        private static bool Clear(Vector3 center, Vector3 halfExtents, Quaternion rot, Transform ignore)
        {
            foreach (Collider c in Physics.OverlapBox(center, halfExtents, rot, ~0, QueryTriggerInteraction.Ignore))
            {
                if (c == null || c.CompareTag("Ground")) continue;
                if (ignore != null && c.transform.IsChildOf(ignore)) continue;
                if (c.GetComponentInParent<PlayerMove>() != null) continue;
                if (c.bounds.size.y < 0.5f) continue;
                return false;
            }
            return true;
        }

        /// <summary>
        /// 위에서 아래로 쏴서 맨 위 바닥을 찾는다. Ground 태그가 아니거나(바위/레일/물 위) 물·강바닥이면 false.
        /// </summary>
        private static bool GroundAt(Vector3 point, float referenceY, Transform ignore, out float groundY, out Vector3 normal)
        {
            groundY = 0f;
            normal = Vector3.up;
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(point.x, referenceY + 40f, point.z), Vector3.down, 120f, ~0, QueryTriggerInteraction.Collide);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit hit in hits)
            {
                if (ignore != null && hit.collider.transform.IsChildOf(ignore)) continue;
                if (hit.collider.GetComponentInParent<PlayerMove>() != null) continue;
                string name = hit.collider.name;
                if (name.IndexOf("Water", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Lake", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Riverbed", System.StringComparison.OrdinalIgnoreCase) >= 0) return false;   // 물 (트리거여도)
                if (hit.collider.isTrigger) continue;
                if (!hit.collider.CompareTag("Ground")) return false;   // 맨 위가 바닥이 아님
                groundY = hit.point.y;
                normal = hit.normal;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 이 스크립트는 다른 오브젝트보다 먼저(Awake) 돌아서 길찾기 지도가 아직 안 올라왔을 수 있다 → 미리 올린다
        /// (NavMeshSurface.AddData는 이미 올라가 있으면 아무것도 안 한다. 다시 굽는 것이 아님).
        /// </summary>
        private static bool EnsureNavMesh()
        {
            bool any = false;
            foreach (Unity.AI.Navigation.NavMeshSurface s in FindObjectsByType<Unity.AI.Navigation.NavMeshSurface>(FindObjectsSortMode.None))
            {
                if (s == null || s.navMeshData == null || !s.isActiveAndEnabled) continue;
                s.AddData();
                any = true;
            }
            return any;
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        #endregion

        #region 트럭 옮기기

        private void MoveTruck()
        {
            TruckInformation info = FindFirstObjectByType<TruckInformation>();
            if (info == null)
            {
                Debug.LogWarning("[TruckSpawnPoint] 씬에서 트럭(TruckInformation)을 찾지 못했습니다.");
                return;
            }

            Rigidbody body = info.GetComponentInParent<Rigidbody>();
            Transform truck = body != null ? body.transform : info.transform;
            Collider[] own = truck.GetComponentsInChildren<Collider>(true);

            // 트럭 기준점에서 바퀴 밑까지의 높이 (예전에는 씬에 놓인 트럭이 바닥에서 떠 있던 높이를 그대로 써서 약 6m 위에서 떨어졌다)
            float clearance = WheelClearance(truck);

            Vector3 target = transform.position;
            if (TryGroundY(target, own, out float groundY)) target.y = groundY + clearance;
            Quaternion rotation = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);

            truck.SetPositionAndRotation(target, rotation);
            if (body != null)
            {
                body.position = target;
                body.rotation = rotation;
#if UNITY_6000_0_OR_NEWER
                body.linearVelocity = Vector3.zero;
#else
                body.velocity = Vector3.zero;
#endif
                body.angularVelocity = Vector3.zero;
            }
            Physics.SyncTransforms();
        }

        /// <summary>트럭 기준점이 바닥에서 떠 있어야 하는 높이: 바퀴(콜라이더 / 모델) 맨 아래 + 조금.</summary>
        private static float WheelClearance(Transform truck)
        {
            float pivot = truck.position.y;
            float bottom = float.PositiveInfinity;
            foreach (WheelCollider w in truck.GetComponentsInChildren<WheelCollider>(true))
            {
                float scale = Mathf.Abs(w.transform.lossyScale.y);
                bottom = Mathf.Min(bottom, w.transform.TransformPoint(w.center).y - (w.suspensionDistance + w.radius) * scale);
            }
            foreach (Renderer r in truck.GetComponentsInChildren<Renderer>(false))
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !r.enabled) continue;
                bottom = Mathf.Min(bottom, r.bounds.min.y);
            }
            if (float.IsInfinity(bottom)) return 0.5f;
            return Mathf.Clamp(pivot - bottom, 0f, 3f) + 0.15f;
        }

        private static bool TryGroundY(Vector3 point, Collider[] ignore, out float groundY)
        {
            groundY = 0f;
            RaycastHit[] hits = Physics.RaycastAll(point + Vector3.up * 20f, Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.NaN;
            foreach (RaycastHit hit in hits)
            {
                if (System.Array.IndexOf(ignore, hit.collider) >= 0) continue;
                if (float.IsNaN(best) || Mathf.Abs(hit.point.y - point.y) < Mathf.Abs(best - point.y)) best = hit.point.y;
            }
            if (float.IsNaN(best)) return false;
            groundY = best;
            return true;
        }

        #endregion

        #region 씬 뷰 표시

        private void OnDrawGizmos()
        {
            Gizmos.matrix = Matrix4x4.TRS(transform.position, Quaternion.Euler(0f, transform.eulerAngles.y, 0f), Vector3.one);
            Gizmos.color = new Color(0.3f, 0.6f, 1f, 0.15f);
            Gizmos.DrawCube(new Vector3(0f, previewSize.y * 0.5f, 0f), previewSize);
            Gizmos.color = new Color(0.3f, 0.6f, 1f, 0.9f);
            Gizmos.DrawWireCube(new Vector3(0f, previewSize.y * 0.5f, 0f), previewSize);
            Vector3 tip = new Vector3(0f, 0.2f, previewSize.z * 0.5f + 1.5f);
            Gizmos.DrawLine(new Vector3(0f, 0.2f, 0f), tip);
            Gizmos.DrawLine(tip, tip + new Vector3(-0.6f, 0f, -0.8f));
            Gizmos.DrawLine(tip, tip + new Vector3(0.6f, 0f, -0.8f));
            Gizmos.matrix = Matrix4x4.identity;
#if UNITY_EDITOR
            UnityEditor.Handles.Label(transform.position + Vector3.up * (previewSize.y + 0.5f), "Truck Spawn (앞 →)");
#endif
        }

        private void OnDrawGizmosSelected()
        {
            if (!randomStart) return;
            // 무작위 시작 지역 (주황 박스)
            Gizmos.color = new Color(1f, 0.6f, 0.15f, 0.9f);
            Gizmos.DrawWireCube(new Vector3(areaCenter.x, transform.position.y + 1f, areaCenter.z), new Vector3(areaSize.x, 2f, areaSize.z));
        }

        #endregion
    }
}
