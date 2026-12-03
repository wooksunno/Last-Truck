using System.Collections.Generic;
using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 맵의 물 표면(호수·연못·동굴 호수·바다) 목록과 "여기 물이 몇 m 깊이인가" 조회.
    ///
    /// - 물 = 이름이나 재질 이름에 "Water"가 들어간 렌더러 (FishingController와 같은 규칙).
    ///   콜라이더가 없는 물에는 얇은 트리거 상자를 붙여서 낚시·수영 판정에 쓴다.
    /// - 물 표면 콜라이더는 트럭·떨어진 아이템·낚시찌용으로 그대로 두고,
    ///   플레이어 캐릭터만 <see cref="IgnoreFor"/>로 충돌을 꺼서 물속으로 들어가게 한다.
    /// </summary>
    public static class WaterSurfaces
    {
        private static readonly List<Collider> Colliders = new List<Collider>();
        private static readonly HashSet<Collider> Set = new HashSet<Collider>();
        private static bool _scanned;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Colliders.Clear();
            Set.Clear();
            _scanned = false;
        }

        /// <summary>물 표면 콜라이더를 한 번 모은다 (꺼져 있는 청크의 물도 포함).</summary>
        public static void EnsureScanned()
        {
            if (_scanned) return;
            _scanned = true;
            foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (r is ParticleSystemRenderer || !r.gameObject.scene.IsValid()) continue;
                string mat = r.sharedMaterial != null ? r.sharedMaterial.name : "";
                if (!r.name.Contains("Water") && !mat.Contains("Water")) continue;
                Collider c = r.GetComponent<Collider>();
                if (c == null)
                {
                    var box = r.gameObject.AddComponent<BoxCollider>();
                    box.isTrigger = true;
                    Vector3 size = r.transform.InverseTransformVector(r.bounds.size);
                    box.size = new Vector3(Mathf.Abs(size.x), Mathf.Max(0.05f, Mathf.Abs(size.y)), Mathf.Abs(size.z));
                    box.center = r.transform.InverseTransformPoint(r.bounds.center);
                    c = box;
                }
                // 같은 물체에 콜라이더가 여럿이면(구 콜라이더 등) 모두 물로 본다
                foreach (Collider each in r.GetComponents<Collider>())
                    if (Set.Add(each)) Colliders.Add(each);
                if (Set.Add(c)) Colliders.Add(c);
            }
        }

        public static bool IsWater(Collider c)
        {
            EnsureScanned();
            return c != null && Set.Contains(c);
        }

        /// <summary>
        /// pos 위치(발)의 물 표면 높이. pos 위 above m 안쪽에 물 표면이 있고,
        /// 표면과 발 사이에 땅/천장이 없을 때만 true (물 아래 동굴에 있으면 물이 아니다).
        /// </summary>
        public static bool SurfaceAt(Vector3 pos, float above, out float surfaceY)
        {
            EnsureScanned();
            surfaceY = float.NegativeInfinity;
            var ray = new Ray(new Vector3(pos.x, pos.y + above, pos.z), Vector3.down);
            float reach = above + 3f;
            for (int i = 0; i < Colliders.Count; i++)
            {
                Collider c = Colliders[i];
                if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                Bounds b = c.bounds;
                if (pos.x < b.min.x || pos.x > b.max.x || pos.z < b.min.z || pos.z > b.max.z) continue;
                if (b.max.y < pos.y - 3f || b.min.y > pos.y + above) continue;
                if (c.Raycast(ray, out RaycastHit hit, reach) && hit.point.y > surfaceY) surfaceY = hit.point.y;
            }
            if (float.IsNegativeInfinity(surfaceY)) return false;
            if (surfaceY <= pos.y) return true;   // 물이 발보다 아래 (다리·트럭 위 등) — 깊이 0 이하로 돌려준다

            // 표면과 발 사이에 단단한 것(천장/땅)이 있으면 물속이 아니다
            float gap = surfaceY - pos.y;
            Vector3 top = new Vector3(pos.x, surfaceY - 0.02f, pos.z);
            RaycastHit[] hits = Physics.RaycastAll(top, Vector3.down, Mathf.Max(0f, gap - 0.35f), ~0, QueryTriggerInteraction.Ignore);
            foreach (RaycastHit h in hits)
            {
                if (Set.Contains(h.collider)) continue;
                if (h.collider.GetComponent<CharacterController>() != null) continue;   // 사람/몬스터
                if (h.collider.attachedRigidbody != null && !h.collider.attachedRigidbody.isKinematic) continue;
                return false;
            }
            return true;
        }

        /// <summary>발이 물 표면 아래 몇 m인가 (물이 없으면 0).</summary>
        public static float Depth(Vector3 feet, out float surfaceY)
        {
            if (!SurfaceAt(feet, 2.5f, out surfaceY)) return 0f;
            return Mathf.Max(0f, surfaceY - feet.y);
        }

        /// <summary>이 콜라이더(플레이어 캐릭터)가 근처 물 표면을 밟지 않고 통과하게 한다. 청크가 꺼졌다 켜지면 풀리므로 주기적으로 다시 부른다.</summary>
        public static void IgnoreFor(Collider body, Vector3 near, float radius)
        {
            if (body == null) return;
            EnsureScanned();
            float r2 = radius * radius;
            for (int i = 0; i < Colliders.Count; i++)
            {
                Collider c = Colliders[i];
                if (c == null || c.isTrigger || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                if (c.bounds.SqrDistance(near) > r2) continue;
                Physics.IgnoreCollision(body, c, true);
            }
        }

        /// <summary>물 표면은 빼고 쏘는 레이 (물 위에 "서 있다"고 착각하지 않게). self는 무시할 자기 충돌체.</summary>
        public static bool RaycastSolid(Vector3 origin, Vector3 dir, float distance, out RaycastHit best, int mask = ~0, Collider self = null)
        {
            EnsureScanned();
            return Nearest(Physics.RaycastAll(origin, dir, distance, mask, QueryTriggerInteraction.Ignore), self, out best);
        }

        /// <summary>물 표면은 빼고 쏘는 구 (발밑 땅 찾기).</summary>
        public static bool SphereCastSolid(Vector3 origin, float radius, Vector3 dir, float distance, out RaycastHit best, int mask = ~0, Collider self = null)
        {
            EnsureScanned();
            return Nearest(Physics.SphereCastAll(origin, radius, dir, distance, mask, QueryTriggerInteraction.Ignore), self, out best);
        }

        private static bool Nearest(RaycastHit[] hits, Collider self, out RaycastHit best)
        {
            best = default;
            bool found = false;
            foreach (RaycastHit h in hits)
            {
                if (h.collider == self || Set.Contains(h.collider)) continue;
                if (h.distance <= 0f && h.point == Vector3.zero) continue;   // 처음부터 겹쳐 있던 것 (SphereCastAll)
                if (!found || h.distance < best.distance) { best = h; found = true; }
            }
            return found;
        }

        /// <summary>헤엄치다 바로 앞에 뭍(물가 턱)이 있는가 → Space로 뛰어오를 수 있다.</summary>
        public static bool NearBank(Vector3 feet, Vector3 forward, float bodyRadius)
        {
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) return false;
            forward.Normalize();
            float reach = bodyRadius + 0.9f;
            Vector3 origin = feet + Vector3.up * 0.5f;
            if (RaycastSolid(origin, forward, reach, out RaycastHit hit) && hit.collider.GetComponent<CharacterController>() == null)
                return true;
            // 앞쪽 바닥이 발보다 0.6m 넘게 높아도 뭍
            return RaycastSolid(origin + forward * reach + Vector3.up * 1.2f, Vector3.down, 1.1f, out _);
        }
    }
}
