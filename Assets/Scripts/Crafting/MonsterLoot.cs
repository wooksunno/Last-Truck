using System.Collections.Generic;
using UnityEngine;

namespace CraftingSystem
{
    /// <summary>
    /// 몬스터가 죽으면 그 자리에 고기와 젖은 가죽을 떨어뜨린다 (E키로 줍는 DroppedItem).
    /// 좀비는 고기 대신 항상 썩은 고기가 나오고, 다른 몬스터는 일정 확률로 썩은 고기가 나온다 (트럭에서 약초와 합치면 고기가 된다).
    ///  - 멀티플레이: 죽음은 모든 컴퓨터에서 같이 처리되고(NetworkHealth → Damageable.OnNetworkDeath),
    ///    전리품은 각자 화면에 따로 떨어진다. 그래서 같이 잡은 사람 모두가 자기 몫을 주울 수 있다.
    ///  - 밤에는 "하룻밤을 넘기면 가방(가죽 파우치 배낭) 하나"가 기준이다: 배낭에 드는 가죽 수(3장)만큼만, 처치 수에 맞춰 나눠서 나온다.
    ///    좀비가 10마리든 60마리든 하룻밤에 나오는 양은 같다. 낮에 잡은 몬스터는 낮은 확률로만 떨어뜨린다.
    /// </summary>
    public static class MonsterLoot
    {
        // 하룻밤에 나오는 최대 수 (한 사람 기준. 멀티플레이는 각자 자기 몫이 따로 떨어진다)
        private const int NightHides = 3;          // 가죽 파우치 배낭 하나에 드는 가죽 수
        private const int NightMeats = 4;
        private const int MaxKillsPerHide = 6;     // 많이 몰려오는 밤에도 이만큼 잡으면 가죽 한 장은 나온다
        private const float NightMeatChance = 0.25f;

        // 낮에 만난 몬스터
        private const float DayHideChance = 0.1f;
        private const float DayMeatChance = 0.3f;

        // 고기 대신 썩은 고기가 나올 확률
        private const float RottenChance = 0.35f;

        private static readonly HashSet<int> Dropped = new HashSet<int>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Dropped.Clear();
            _night = -1;
            StartNight(-1);
        }

        // 이번 밤에 떨어뜨린 수
        private static int _night = -1;
        private static int _hides, _meats, _blockKills, _hideAt;

        private static void StartNight(int night)
        {
            _night = night;
            _hides = _meats = _blockKills = _hideAt = 0;
        }

        /// <summary>가죽/고기를 이번에 떨어뜨릴지 정한다.</summary>
        private static void Roll(out bool hide, out bool meat)
        {
            GameManager gm = GameManager.Instance;
            if (gm == null || gm.CurrentPhase != GameManager.GamePhase.Night)
            {
                hide = Random.value < DayHideChance;
                meat = Random.value < DayMeatChance;
                return;
            }

            if (gm.CurrentCycle != _night) StartNight(gm.CurrentCycle);

            // 가죽: 이번 밤 몬스터 수를 셋으로 나눈 묶음마다 무작위로 한 마리가 떨어뜨린다 (첫 밤 10마리 → 3마리에 하나)
            int block = Mathf.Clamp(gm.NightMonsterQuota / NightHides, 1, MaxKillsPerHide);
            if (_blockKills == 0) _hideAt = Random.Range(0, block);
            hide = _hides < NightHides && _blockKills == _hideAt;
            if (hide) _hides++;
            if (++_blockKills >= block) _blockKills = 0;

            meat = _meats < NightMeats && Random.value < NightMeatChance;
            if (meat) _meats++;
        }

        /// <summary>monster가 몬스터면 전리품을 떨어뜨린다 (같은 몬스터는 한 번만).</summary>
        public static void Drop(GameObject monster, int maxHealth)
        {
            if (monster == null || !IsMonster(monster))
                return;
            if (!Dropped.Add(monster.GetInstanceID()))
                return;

            LastTruck.ProgressMissions.NotifyMonsterKilled();   // 성장 임무의 처치 수

            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            ItemData meat = catalog.GetItem(ItemIds.Meat);
            ItemData rotten = catalog.GetItem(ItemIds.RottenMeat);
            // 좀비는 항상 썩은 고기만 남긴다 (트럭에서 약초와 합쳐야 먹을 수 있는 고기가 된다).
            // 그 밖의 몬스터는 일정 확률로만 썩은 고기.
            if (rotten != null && (IsZombie(monster) || Random.value < RottenChance))
                meat = rotten;
            ItemData hide = catalog.GetItem(ItemIds.WetHide);

            Roll(out bool dropHide, out bool dropMeat);
            int meatCount = dropMeat ? 1 : 0;
            int hideCount = dropHide ? 1 : 0;

            Vector3 at = monster.transform.position;
            Vector3 side = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f) * Vector3.forward * 0.6f;
            if (meat != null && meatCount > 0)
                DroppedItem.SpawnAt(at + side, meat, meatCount);
            if (hide != null && hideCount > 0)
                DroppedItem.SpawnAt(at - side, hide, hideCount);
        }

        /// <summary>좀비인가 (Synty 좀비 모델에 붙는 ZombieVariant가 있으면 좀비. 싱글/멀티 몬스터 모두 이 모델을 쓴다).</summary>
        private static bool IsZombie(GameObject go)
        {
            return go.GetComponentInChildren<LastTruck.ZombieVariant>(true) != null
                || go.name.IndexOf("Zombie", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsMonster(GameObject go)
        {
            return go.GetComponent<MonsterAI>() != null
                || go.GetComponent<LastTruck.Networking.NetworkMonster>() != null;
        }
    }
}
