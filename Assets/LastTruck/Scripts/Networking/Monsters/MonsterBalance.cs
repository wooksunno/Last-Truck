using UnityEngine;

namespace LastTruck.Networking
{
    /// <summary>
    /// 좀비 수/강함 전체 조절 (한 곳에서 바꾸게 모아 둠). 보스(빅 보이, 중간보스)는 그대로다.
    ///  - 일반 좀비 스폰 수 ×2, 그만큼 더 빨리(간격 ×0.5) 나오고 동시에 살아 있는 최대 수도 ×2.
    ///  - 일반 좀비 체력 ×0.7, 공격력 ×0.7 (많이 몰려오지만 쉽게 쓰러진다).
    /// 쓰는 곳: GameManager(밤 쿼터), MonsterSpawner(간격/무리/상한), SurvivalDirector(생존 조건 밤의 흘려보내기/웨이브/처치 목표),
    ///          NetworkMonsterSpawning(일반 좀비 체력/공격력).
    /// </summary>
    public static class MonsterBalance
    {
        /// <summary>일반 좀비 스폰 수 배율.</summary>
        public const float SpawnCountScale = 2f;
        /// <summary>스폰 속도 배율 (2 = 간격이 절반).</summary>
        public const float SpawnRateScale = 2f;
        /// <summary>동시에 살아 있는 최대 수 배율.</summary>
        public const float AliveCapScale = 2f;
        /// <summary>일반 좀비 체력 배율.</summary>
        public const float NormalHealthScale = 0.7f;
        /// <summary>일반 좀비 공격력 배율.</summary>
        public const float NormalDamageScale = 0.7f;

        public static int Count(int count) => Mathf.Max(1, Mathf.RoundToInt(count * SpawnCountScale));
        public static float Interval(float seconds) => seconds / SpawnRateScale;
        public static int Cap(int cap) => cap <= 0 ? cap : Mathf.Max(1, Mathf.RoundToInt(cap * AliveCapScale));

        /// <summary>보스가 아닌 일반 좀비인가 (빅 보이 종류, 중간보스 등급은 제외).</summary>
        public static bool IsNormal(MonsterKind kind, bool boss) => !boss && kind != MonsterKind.BigBoy;
    }
}
