using System.Collections;
using UnityEngine;

namespace CraftingSystem
{
    /// <summary>
    /// 맵의 특산물 구역 안에 배치되는 채집 오브젝트.
    /// LastTruck.PlayerInteract(E키 꾹 누르기, OverlapSphere) 방식으로 상호작용한다.
    /// </summary>
    public class SpecialResourceNode : MonoBehaviour, LastTruck.IHoldInteractable, LastTruck.IInteractLabel, IGatherOutline
    {
        // 이름은 띄우지 않는다. 캘 수 있는 상태(고갈 아님 + 도구/장비 조건 충족)면 가까이 갔을 때 윤곽선이 굵게 나온다.
        public bool CanGatherNow => !_depleted && GatherRules.MeetsRequirement(requiredTier, requiredItemId);
        public GameObject OutlineRoot => gameObject;

        [SerializeField] private string displayName = "특산물";
        [SerializeField] private ItemData item;
        [SerializeField] private int amount = 1;
        [Tooltip("채집에 필요한 최소 도구 등급. 0 = 맨손 채집 가능. 1/2/3 키로 선택한 슬롯을 기준으로 판정한다.")]
        [SerializeField] private int requiredTier = 0;
        [Tooltip("채집에 필요한 특정 장비 아이템 ID(예: 장갑, 수동 펌프). 비어있으면 무시된다. 1/2/3 키로 선택한 슬롯을 기준으로 판정한다.")]
        [SerializeField] private string requiredItemId = "";
        [Tooltip("E키를 꾹 누르고 있어야 하는 시간(초). 0 이하면 즉시 채집(기존 방식).")]
        [SerializeField] private float gatherHoldSeconds = 0f;

        [Tooltip("고갈까지 필요한 채집 횟수 범위(무작위). maxHits가 0이면 고갈되지 않는다.")]
        [SerializeField] private int minHits = 0;
        [SerializeField] private int maxHits = 0;
        [Tooltip("고갈 후 다시 채집 가능해지기까지 걸리는 시간(초) 범위(무작위).")]
        [SerializeField] private float minRegenSeconds = 0f;
        [SerializeField] private float maxRegenSeconds = 0f;

        [Tooltip("채집 시 원래 자원 대신 일정 확률로 나오는 흔한 보너스 아이템(예: 철광맥의 돌). 없으면 무시.")]
        [SerializeField] private ItemData commonBonusItem;
        [SerializeField] private float commonBonusChance = 0f;
        [Tooltip("채집 시 원래 자원 대신 낮은 확률로 나오는 희귀 보너스 아이템(예: 철광맥의 백금). 없으면 무시.")]
        [SerializeField] private ItemData rareBonusItem;
        [SerializeField] private float rareBonusChance = 0f;

        private int _remainingHits = -1;
        private bool _depleted;
        private Renderer[] _cachedRenderers;
        private Collider[] _cachedColliders;
        private Collider _ownCollider;

        // 채집 UI에 표시할 이름/요구 조건
        public string InteractLabel => displayName;
        public string InteractSubLabel => DepthMultiplier >= 1.1f ?$"깊은 광맥 ×{DepthMultiplier:0.0}" : "";
        public Color InteractLabelColor => item != null && item.itemID == ItemIds.CopperOre ? new Color(1f, 0.5f, 0.32f)   // 적동색 (금과 구분)
            : item != null && item.itemID == ItemIds.IronOre ? new Color(0.72f, 0.82f, 1f)
            : item != null && item.itemID == ItemIds.Platinum ? new Color(1f, 0.85f, 0.25f)   // 금 (아이템 ID는 platinum_ore 그대로)
            : item != null && item.itemID == ItemIds.Diamond ? new Color(0.45f, 0.9f, 1f) : Color.white;

        // public float RequiredHoldSeconds => gatherHoldSeconds;

        public float RequiredHoldSeconds
        {
            get
            {
                float baseSeconds = gatherHoldSeconds;
                var player = GatherRules.Player;
                bool unmet = !GatherRules.MeetsRequirement(player, requiredTier, requiredItemId);
                if (baseSeconds <= 0f && !unmet) return 0f;
                // 캘 수 있는 도구면 빠르게(요구 등급보다 좋은 도구일수록 더 빠르게). 못 캐는 경우는 아래에서 10배로 느려진다.
                if (!unmet) baseSeconds *= GatherRules.ToolSpeedFactor(player, requiredTier) * GatherRules.GlobalTimeScale;   // 전체 채집 속도 조절 (GatherRules.GlobalTimeScale)
                if (player != null && player.TryGetComponent<LastTruck.CharacterAbilityController>(out var abilityController))
                    baseSeconds = abilityController.GetCalculatedMiningTime(item, baseSeconds);   // 광부: 광물 노드만 빨라진다
                // 조건(도구 등급/장비)을 못 맞추면 훨씬 오래 걸리고, 끝나도 아이템을 얻지 못한다(Interact에서 막는다).
                return unmet ? Mathf.Max(baseSeconds, 1f) * GatherRules.UnmetTimeMultiplier : baseSeconds;
            }
        }

        public void Configure(string name, ItemData itemData, int amt, int tier = 0,
            int minHitsRange = 0, int maxHitsRange = 0, float minRegen = 0f, float maxRegen = 0f,
            string requiredItem = "", float holdSeconds = 0f,
            ItemData commonBonus = null, float commonBonusProbability = 0f,
            ItemData rareBonus = null, float rareBonusProbability = 0f)
        {
            displayName = name;
            item = itemData;
            amount = amt;
            requiredTier = tier;
            minHits = minHitsRange;
            maxHits = maxHitsRange;
            minRegenSeconds = minRegen;
            maxRegenSeconds = maxRegen;
            requiredItemId = requiredItem;
            gatherHoldSeconds = holdSeconds;
            commonBonusItem = commonBonus;
            commonBonusChance = commonBonusProbability;
            rareBonusItem = rareBonus;
            rareBonusChance = rareBonusProbability;

            RollRemainingHits();
        }

        private void Awake()
        {
            // 자식 오브젝트로 붙은 광석 모델도 함께 숨기고/되살리기 위해 자식까지 포함해서 캐시한다.
            _cachedRenderers = GetComponentsInChildren<Renderer>(true);
            _cachedColliders = GetComponentsInChildren<Collider>(true);
            _ownCollider = GetComponent<Collider>();

            // _remainingHits는 직렬화되지 않는다. 에디터에서 미리 Configure()를 호출해 씬에
            // 배치해둔 노드는(런타임에 Configure가 다시 불리지 않으므로) Play 진입 시 여기서
            // 최초 1회 굴려줘야 고갈 로직이 정상 동작한다. Configure가 나중에 또 불리면 거기서 다시 굴린다.
            RollRemainingHits();
            AllNodes.Add(this);
        }

        private void Start()
        {
            // 기름 웅덩이: 유정 머리 + 시추 삼각대를 세우고, 손 펌프로 퍼는 동안 기름이 솟는 연출을 붙인다 (모양만, 코드로 만든다)
            if (item != null && item.itemID == ItemIds.Oil && GetComponent<OilWellRig>() == null)
                gameObject.AddComponent<OilWellRig>();
        }

        private void OnDestroy()
        {
            AllNodes.Remove(this);
        }

        /// <summary>이 노드에서 채집에 성공했을 때 (내 화면에서만, 조건을 맞춘 경우). 연출용.</summary>
        public event System.Action Harvested;

        #region 멀티플레이 연동 (LastTruck.Networking.NetworkGathering)

        // 멀티플레이에서는 고갈/재생성을 호스트만 계산하고 모두에게 알린다.
        // 클라이언트는 채집 요청만 보내고, 호스트가 굴린 결과 아이템을 받는다.

        /// <summary>씬에 있는 모든 특산물 노드 (위치로 같은 노드를 찾는다 - 모든 컴퓨터가 같은 시드로 같은 맵을 만든다).</summary>
        public static readonly System.Collections.Generic.List<SpecialResourceNode> AllNodes =
            new System.Collections.Generic.List<SpecialResourceNode>();

        /// <summary>호스트: 고갈(true) / 재생성(false) 순간을 알린다.</summary>
        public static event System.Action<SpecialResourceNode, bool> DepletionChanged;

        public bool IsDepleted => _depleted;
        public ItemData Item => item;
        /// <summary>캐는 데 필요한 곡괭이 등급 (튜토리얼이 "이 광석엔 어떤 곡괭이"를 알려 줄 때 쓴다).</summary>
        public int RequiredTier => requiredTier;
        public int Amount => EffectiveAmount;

        // ───── 깊이 보너스: 광물은 깊은 곳에 있을수록 한 번에 더 많이 나온다 ─────
        // 지표(높이 2) 기준 1배, 깊이 DepthForDouble(50m) 이상이면 ResourceBalance.MaxDepthBonus배(1.5). 채석장 구덩이 바닥/지하 동굴이 가장 많이 나온다.
        public const float SurfaceY = 2f;
        public const float DepthForDouble = 50f;

        /// <summary>구리/철/금/다이아 광물인가 (한 번 캐면 사라지고, 캐는 동안 곡괭이 모션이 나온다).</summary>
        public bool IsMineral => item != null && (item.itemID == ItemIds.CopperOre || item.itemID == ItemIds.IronOre
                                                   || item.itemID == ItemIds.PlatinumOre || item.itemID == ItemIds.Diamond);

        public float DepthMultiplier => IsMineral ? 1f + (ResourceBalance.MaxDepthBonus - 1f) * Mathf.Clamp01((SurfaceY - transform.position.y) / DepthForDouble) : 1f;

        /// <summary>밸런스 표(ResourceBalance)와 깊이 보너스를 반영한 1회 채집량.</summary>
        public int EffectiveAmount => Mathf.Max(1, Mathf.RoundToInt(ResourceBalance.NodeAmount(item != null ? item.itemID : "", amount) * DepthMultiplier));

        // ───── 일시 정지: 기름 웅덩이에 펌프잭이 설치되면 손 펌프로는 못 퍼게 막는다 ─────
        public bool Suppressed { get; private set; }

        public void SetSuppressed(bool suppressed)
        {
            Suppressed = suppressed;
            if (_ownCollider == null) _ownCollider = GetComponent<Collider>();
            if (_ownCollider != null) _ownCollider.enabled = !suppressed && !_depleted;
        }
        public ItemData CommonBonusItem => commonBonusItem;
        public ItemData RareBonusItem => rareBonusItem;

        /// <summary>호스트: 한 번 채집한다 (보너스 굴림 + 횟수 차감 + 고갈). 고갈 상태면 false.</summary>
        public bool TryTakeHit(out ItemData gathered, out int gatheredAmount)
        {
            gathered = null;
            gatheredAmount = 0;
            if (_depleted || item == null)
                return false;

            gathered = RollGatherItem();
            gatheredAmount = EffectiveAmount;

            if (_remainingHits > 0)
            {
                _remainingHits--;
                if (_remainingHits <= 0)
                    Deplete();
            }
            return true;
        }

        /// <summary>클라이언트: 호스트가 알려준 고갈 상태를 화면에 반영한다.</summary>
        public void ApplyNetworkDepleted(bool depleted)
        {
            bool wasDepleted = _depleted;
            _depleted = depleted;
            if (depleted && wasDepleted) return;   // 호스트: 이미 깨지는 연출 중 (자기 RPC를 다시 받은 경우)
            if (depleted && IsMineral && isActiveAndEnabled) StartCoroutine(BreakThenHide());
            else SetVisible(!depleted);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            AllNodes.Clear();
            DepletionChanged = null;
        }

        #endregion

        private void RollRemainingHits()
        {
            // 광물은 한 번 캐면 바로 사라진다 (재생 시간이 지나면 다시 생긴다)
            if (IsMineral) { _remainingHits = 1; return; }
            _remainingHits = maxHits > 0 ? Random.Range(minHits, maxHits + 1) : -1;
        }

        private void Deplete()
        {
            _depleted = true;
            if (IsMineral && isActiveAndEnabled) StartCoroutine(BreakThenHide());
            else SetVisible(false);
            DepletionChanged?.Invoke(this, true);
            StartCoroutine(RegenRoutine());
        }

        /// <summary>
        /// 광물이 깨지는 연출: 충돌을 바로 끄고, 살짝 부풀었다가 납작하게 줄어들며 사라진 뒤 원래 크기로 돌려 놓는다 (재생 때 다시 보이게).
        /// </summary>
        private IEnumerator BreakThenHide()
        {
            if (_cachedColliders != null) foreach (var c in _cachedColliders) if (c != null) c.enabled = false;
            TreeShake shake = GetComponent<TreeShake>();
            if (shake != null) shake.enabled = false;

            Transform t = transform;
            Vector3 startScale = t.localScale;
            const float seconds = 0.35f;
            float time = 0f;
            while (time < seconds)
            {
                time += Time.deltaTime;
                float k = Mathf.Clamp01(time / seconds);
                float grow = k < 0.25f ? Mathf.Lerp(1f, 1.15f, k / 0.25f) : Mathf.Lerp(1.15f, 0f, (k - 0.25f) / 0.75f);
                float flat = k < 0.25f ? grow : grow * Mathf.Lerp(1f, 0.4f, (k - 0.25f) / 0.75f);   // 위에서 눌린 듯 납작하게
                t.localScale = new Vector3(startScale.x * grow, startScale.y * flat, startScale.z * grow);
                yield return null;
            }

            t.localScale = startScale;
            if (shake != null) shake.enabled = true;
            if (_depleted) SetVisible(false);
            else SetVisible(true);   // 연출 도중에 다시 생겼으면 (재생 시간이 아주 짧은 경우) 그대로 보이게
        }

        private void SetVisible(bool on)
        {
            if (_cachedRenderers != null) foreach (var r in _cachedRenderers) if (r != null) r.enabled = on;
            if (_cachedColliders != null) foreach (var c in _cachedColliders) if (c != null) c.enabled = on;
            if (Suppressed && _ownCollider != null) _ownCollider.enabled = false;   // 펌프잭이 있는 동안은 계속 막아 둔다
        }

        private IEnumerator RegenRoutine()
        {
            float wait = maxRegenSeconds > 0f ? Random.Range(minRegenSeconds, maxRegenSeconds) : 0f;
            yield return new WaitForSeconds(wait);

            RollRemainingHits();
            _depleted = false;
            SetVisible(true);
            DepletionChanged?.Invoke(this, false);
        }

        /// <summary>
        /// 광맥처럼 원래 자원 대신 다른 아이템이 나올 확률을 굴린다.
        /// 희귀 보너스를 먼저 굴리고, 안 걸리면 흔한 보너스를 굴린다.
        /// </summary>
        private ItemData RollGatherItem()
        {
            if (rareBonusItem != null && Random.value < rareBonusChance)
                return rareBonusItem;

            if (commonBonusItem != null && Random.value < commonBonusChance)
                return commonBonusItem;

            return item;
        }

        public void Interact(GameObject player)
        {
            if (_depleted || Suppressed)
                return;

            if (item == null)
            {
                Debug.LogWarning($"[SpecialResourceNode] {displayName}: 아이템 데이터가 없습니다.");
                return;
            }

            PlayerInventory inventory = player.GetComponent<PlayerInventory>();
            if (inventory == null)
                return;

            if (requiredTier > 0 || !string.IsNullOrEmpty(requiredItemId))
            {
                InventorySlot hand = inventory.SelectedSlot;
                bool hasHandItem = hand != null && !hand.IsEmpty && hand.item != null;
                bool tierOk = requiredTier <= 0 || (hasHandItem && hand.item.toolTier >= requiredTier);
                bool itemOk = string.IsNullOrEmpty(requiredItemId) || (hasHandItem && hand.item.itemID == requiredItemId);
                if (!tierOk || !itemOk)
                {
                    Debug.LogWarning($"[SpecialResourceNode] {displayName}: 1/2/3 키로 선택한 슬롯에 적합한 도구/장비를 들고 있어야 채집할 수 있습니다.");
                    return;
                }

                // 요구한 도구가 한 번 닳는다 (내구도가 없는 장비, 예: 가죽 장갑은 그대로)
                inventory.WearSelectedTool();
            }

            Harvested?.Invoke();

            // 멀티플레이: 호스트가 채집 결과(보너스/고갈)를 정한다.
            if (LastTruck.Networking.NetworkGathering.TryHandleGather(this, inventory))
                return;

            ItemData gatherItem = RollGatherItem();

            ////////////////////////
            int finalAmount = EffectiveAmount;   // 깊이 보너스 포함

            if (player.TryGetComponent<LastTruck.CharacterAbilityController>(out var abilityController))
            {
                // 1. 탐험가 능력 적용
                finalAmount = abilityController.GetCalculatedResourceAmount(finalAmount);

                // 2. 광부 능력 적용 (광물 아이템일 경우 추가 보너스)
                finalAmount = abilityController.GetCalculatedMiningAmount(gatherItem, finalAmount);
            }
            //////////////////////

            // 가방에 안 들어가는 만큼은 발밑에 떨어진다
            inventory.AddOrDrop(gatherItem, finalAmount);

            Debug.Log($"[SpecialResourceNode] {displayName}에서 {gatherItem.itemName} x{finalAmount} 획득.");

            if (_remainingHits > 0)
            {
                _remainingHits--;
                if (_remainingHits <= 0)
                    Deplete();
            }
        }
    }
}
