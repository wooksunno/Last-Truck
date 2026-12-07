using UnityEngine;

namespace CraftingSystem
{
    /// <summary>
    /// 채집량 밸런스 (한 곳에서 조절).
    ///
    /// 씬에 저장된 채집량(GatherableProp.amount / SpecialResourceNode.amount)은 맵 빌더마다 따로 정해져서 차이가 컸다.
    ///   돌   : 작은 바위 대부분 1~2개 → 엔딩까지 돌이 270개 넘게 필요한데 너무 적었다 (가장 큰 병목)
    ///   구리 : 한 번에 3~18개, 깊은 광맥 ×2 → 최대 36개. 돌 한 덩이(1~2개)와 차이가 너무 컸다
    /// 그래서 씬 값(raw)은 "이 노드가 큰지 작은지"로만 쓰고, 실제로 나오는 양은 아래 범위로 다시 맞춘다.
    /// 원래 값이 클수록(큰 바위/큰 나무/큰 광맥) 범위 안에서 많이 나오는 순서는 그대로다.
    ///
    /// 수치를 바꾸려면 아래 표만 고치면 된다. (raw 범위는 지금 씬에 실제로 있는 값의 최소/최대)
    /// </summary>
    public static class ResourceBalance
    {
        private struct Range
        {
            public int rawMin, rawMax, min, max;
            public Range(int rawMin, int rawMax, int min, int max) { this.rawMin = rawMin; this.rawMax = rawMax; this.min = min; this.max = max; }

            public int Map(int raw)
            {
                if (rawMax <= rawMin) return min;
                float t = Mathf.Clamp01((raw - rawMin) / (float)(rawMax - rawMin));
                return Mathf.RoundToInt(Mathf.Lerp(min, max, t));
            }
        }

        //                                       씬 원래 값      →  실제 획득량
        private static readonly Range StoneProp  = new Range(1, 6,    3, 8);    // 바위 (예전 1~6, 대부분 1~2)
        private static readonly Range WoodProp   = new Range(2, 15,   4, 12);   // 나무 (예전 2~15)
        private static readonly Range CopperOre  = new Range(3, 18,   3, 7);    // 구리 광맥 (예전 3~18)
        private static readonly Range IronOre    = new Range(2, 9,    2, 5);    // 철 광맥 (예전 2~9)
        private static readonly Range GoldOre    = new Range(1, 4,    1, 3);    // 금 광맥 (아이템 ID platinum_ore, 예전 1~4)
        private static readonly Range DiamondOre = new Range(1, 1,    1, 1);    // 다이아 (예전 1)

        /// <summary>깊은 광맥 보너스 최대 배율 (예전 2배: 깊은 구리 광맥 하나에서 36개가 나왔다).</summary>
        public const float MaxDepthBonus = 1.5f;

        /// <summary>돌/나무 같은 일반 채집 프롭에서 한 번에 나오는 양.</summary>
        public static int PropAmount(string itemId, int raw)
        {
            if (itemId == ItemIds.Stone) return StoneProp.Map(raw);
            if (itemId == ItemIds.Wood) return WoodProp.Map(raw);
            return Mathf.Max(1, raw);   // 약초/들풀/선인장 등은 그대로
        }

        /// <summary>광맥/특산물 노드에서 한 번에 나오는 양 (깊이 보너스 전).</summary>
        public static int NodeAmount(string itemId, int raw)
        {
            if (itemId == ItemIds.CopperOre) return CopperOre.Map(raw);
            if (itemId == ItemIds.IronOre) return IronOre.Map(raw);
            if (itemId == ItemIds.PlatinumOre) return GoldOre.Map(raw);
            if (itemId == ItemIds.Diamond) return DiamondOre.Map(raw);
            return Mathf.Max(1, raw);   // 기름/채석장 돌/나무 더미 등은 그대로
        }
    }
}
