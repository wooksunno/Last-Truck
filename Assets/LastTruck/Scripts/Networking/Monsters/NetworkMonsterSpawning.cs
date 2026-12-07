using Fusion;
using UnityEngine;

namespace LastTruck.Networking
{
    /// <summary>
    /// MonsterSpawner(팀 코드)가 멀티플레이에서 쓰는 창구.
    ///  - 몬스터 스폰은 호스트만 한다 (클라이언트에서는 CanSpawnMonsters = false).
    ///  - 네트워크 몬스터 프리팹(NetworkPrefabRegistry.monsterPrefab)을 Runner.Spawn으로 만들어서
    ///    모든 참가자에게 같은 몬스터가 보이게 한다.
    /// </summary>
    public static class NetworkMonsterSpawning
    {
        /// <summary>이 컴퓨터가 몬스터를 스폰해도 되는가 (싱글플레이 또는 멀티플레이 호스트).</summary>
        public static bool CanSpawnMonsters
        {
            get
            {
                if (!GameLauncher.IsOnlineSession) return true;
                return GameLauncher.Instance != null && GameLauncher.Instance.IsHost;
            }
        }

        /// <summary>멀티플레이 호스트에서 네트워크 몬스터로 스폰해야 하는가.</summary>
        public static bool UseNetworkSpawn => GameLauncher.IsOnlineSession;

        /// <summary>
        /// 멀티플레이 호스트: 네트워크 몬스터를 스폰한다. 실패하면 null.
        /// </summary>
        public static GameObject Spawn(Vector3 position, Quaternion rotation)
        {
            return Spawn(position, rotation, null, 1f, 1f, 1f, false);
        }

        /// <summary>종류를 정해서 스폰한다 (null이면 이번 밤 웨이브 구성으로 고른다).</summary>
        public static GameObject Spawn(Vector3 position, Quaternion rotation, MonsterKind? kind)
        {
            return Spawn(position, rotation, kind, 1f, 1f, 1f, false);
        }

        /// <summary>호스트: 강함 등급(체력/피해 배율, 몸집, 중간보스 여부)을 정해서 스폰한다 (종류는 웨이브 구성).</summary>
        public static GameObject Spawn(Vector3 position, Quaternion rotation, float hpScale, float damageScale, float size, bool boss)
        {
            return Spawn(position, rotation, null, hpScale, damageScale, size, boss);
        }

        /// <summary>호스트: 종류(null = 웨이브 구성)와 강함 등급을 정해서 스폰한다. 실패하면 null.</summary>
        public static GameObject Spawn(Vector3 position, Quaternion rotation, MonsterKind? kind, float hpScale, float damageScale, float size, bool boss)
        {
            GameLauncher launcher = GameLauncher.Instance;
            NetworkRunner runner = launcher != null ? launcher.Runner : null;
            if (runner == null || !runner.IsRunning || !runner.IsServer) return null;

            NetworkPrefabRegistry registry = NetworkPrefabRegistry.Instance;
            if (registry == null || registry.monsterPrefab == null)
            {
                Debug.LogError("[NetworkMonsterSpawning] 네트워크 몬스터 프리팹이 없습니다. " +
                               "메뉴 'LastTruck > Multiplayer > 1. 네트워크 프리팹 생성'을 실행하세요.");
                return null;
            }

            // 몬스터만 관심 영역(AOI) 대상: 멀리 있는 몬스터는 그 플레이어에게 보내지 않는다.
            MonsterKind pickedKind = kind ?? MonsterWaveDirector.HostPickKind(!boss);   // 강화 보스는 빅 보이로 뽑지 않는다
            int night = MonsterWaveDirector.CurrentNight;

            // 좀비 수 조절(MonsterBalance): 일반 좀비는 체력/공격력을 낮춘다 (보스는 그대로)
            if (MonsterBalance.IsNormal(pickedKind, boss))
            {
                hpScale *= MonsterBalance.NormalHealthScale;
                damageScale *= MonsterBalance.NormalDamageScale;
            }
            NetworkObject prefab = registry.GetMonsterPrefab(pickedKind);
            NetworkObject spawned = runner.Spawn(prefab, position, rotation, PlayerRef.None,
                (r, obj) =>
                {
                    NetworkInterest.Apply(r, obj, true);
                    NetworkMonster monster = obj.GetComponent<NetworkMonster>();
                    if (monster != null) monster.InitializeBeforeSpawn(pickedKind, night);
                });
            if (spawned == null) return null;

            NetworkMonster monster = spawned.GetComponent<NetworkMonster>();
            if (monster != null && (!Mathf.Approximately(hpScale, 1f) || !Mathf.Approximately(damageScale, 1f) || !Mathf.Approximately(size, 1f) || boss))
                monster.QueueTier(hpScale, damageScale, size, boss);

            // 킬 집계: 체력이 0이 되는 순간 호스트의 GameManager에 알린다
            // (오브젝트 파괴 시점으로 세면 게임 종료/씬 전환 때 남은 몬스터까지 킬로 잡힌다).
            NetworkHealth health = spawned.GetComponent<NetworkHealth>();
            if (health != null)
            {
                health.DiedOnHost += _ =>
                {
                    if (GameManager.Instance != null) GameManager.Instance.NotifyMonsterKilled();
                };
            }
            return spawned.gameObject;
        }

        /// <summary>호스트: 몬스터를 네트워크에서 치운다 (생존 조건을 달성해서 남은 몬스터를 정리할 때).</summary>
        public static void Despawn(GameObject monster)
        {
            if (monster == null) return;
            GameLauncher launcher = GameLauncher.Instance;
            NetworkRunner runner = launcher != null ? launcher.Runner : null;
            NetworkObject obj = monster.GetComponent<NetworkObject>();
            if (runner == null || !runner.IsRunning || !runner.IsServer || obj == null || !obj.IsValid) return;
            runner.Despawn(obj);
        }

        /// <summary>
        /// 몬스터 한 마리의 스폰 기준점을 비중에 따라 고른다.
        /// 후보: 걸어 다니는 플레이어 각각(standing), 기절한 플레이어 각각(downed), 트럭(truck, 탄 사람은 트럭으로 합침).
        /// </summary>
        public static Transform PickSpawnCenter(float standingWeight, float downedWeight, float truckWeight)
        {
            var candidates = new System.Collections.Generic.List<Transform>();
            var weights = new System.Collections.Generic.List<float>();

            foreach (NetworkPlayer player in NetworkPlayer.All)
            {
                if (player == null || player.Object == null || !player.Object.IsValid || player.IsSeated) continue;
                float weight = player.IsDowned ? downedWeight : standingWeight;
                if (weight <= 0f) continue;
                candidates.Add(player.transform);
                weights.Add(weight);
            }

            LastTruck.TruckInformation truck = Object.FindFirstObjectByType<LastTruck.TruckInformation>();
            if (truck != null && truckWeight > 0f)
            {
                candidates.Add(truck.transform);
                weights.Add(truckWeight);
            }

            if (candidates.Count == 0) return GetSpawnCenter();

            float total = 0f;
            foreach (float w in weights) total += w;
            float roll = Random.value * total;
            for (int i = 0; i < candidates.Count; i++)
            {
                roll -= weights[i];
                if (roll <= 0f) return candidates[i];
            }
            return candidates[candidates.Count - 1];
        }

        /// <summary>이 위치가 어떤 플레이어(기절 포함)와 distance보다 가까운가 (눈앞에 갑자기 생기지 않게).</summary>
        public static bool IsNearAnyPlayer(Vector3 position, float distance)
        {
            float sqr = distance * distance;
            foreach (NetworkPlayer player in NetworkPlayer.All)
            {
                if (player == null || player.IsSeated) continue;
                Vector3 d = player.transform.position - position;
                d.y = 0f;
                if (d.sqrMagnitude < sqr) return true;
            }
            return false;
        }

        /// <summary>멀티플레이에서 몬스터 스폰 기준점: 트럭 (없으면 내 캐릭터).</summary>
        public static Transform GetSpawnCenter()
        {
            LastTruck.TruckInformation truck = Object.FindFirstObjectByType<LastTruck.TruckInformation>();
            if (truck != null) return truck.transform;
            return NetworkPlayer.Local != null ? NetworkPlayer.Local.transform : null;
        }
    }
}
