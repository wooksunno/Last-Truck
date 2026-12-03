using UnityEngine;

namespace LastTruck
{
    public class PlayerInteract : MonoBehaviour
    {
        [Header("상호작용 설정")]
        public float interactRange = 3f;
        public LayerMask interactLayer;
        [Tooltip("(예전 값 - 지금은 설정 창 [조작키]의 '상호작용' 키를 쓴다)")]
        public KeyCode interactKey = KeyCode.E;

        [Header("나무/돌 채집 연출")]
        [Tooltip("E키로 나무/돌을 캐는 동안 주먹으로 때리는 간격(초).")]
        public float gatherPunchInterval = 0.6f;
        [Tooltip("곡괭이를 들고 캘 때 내려찍는 간격(초). 곡괭이 모션이 주먹보다 길다.")]
        public float gatherPickaxeInterval = 0.7f;
        [Tooltip("풀/약초/선인장을 뽑는 동작의 간격(초). 숙여서 뽑는 모션 길이(0.65초)보다 조금 길게.")]
        public float gatherPluckInterval = 0.75f;

        private IInteractable currentInteractable;
        private float _holdTimer;
        private float _nextGatherPunch;
        private Combat.WeaponController _weapon;
        private CraftingSystem.PlayerInventory _inventory;
        private readonly Collider[] _overlaps = new Collider[64];   // 매 프레임 찾으므로 새 배열을 만들지 않고 재사용

        public bool IsHolding { get; private set; }
        public float HoldProgress01 { get; private set; }
        public bool HasNearbyInteractable => currentInteractable != null;
        public IInteractable CurrentInteractable => currentInteractable;

        private void Update()
        {
            Detect_Interactable();

            if (currentInteractable == null)
            {
                ResetHoldState();
                return;
            }

            IHoldInteractable holdable = currentInteractable as IHoldInteractable;

            // 홀드형 상호작용 (누르고 있기)
            if (holdable != null && holdable.RequiredHoldSeconds > 0f)
            {
                if (KeyBindings.Held(GameAction.Interact))
                {
                    // 진행도는 "초"가 아니라 "비율"로 쌓는다.
                    // (초로 쌓으면 느린 도구로 캐다가 빠른 도구로 바꿨을 때, 쌓인 시간이 빠른 도구 기준으로 계산돼 바로 완료되던 문제)
                    _holdTimer += Time.deltaTime / holdable.RequiredHoldSeconds;
                    IsHolding = true;
                    HoldProgress01 = Mathf.Clamp01(_holdTimer);
                    UpdateGatherPunch();

                    if (_holdTimer >= 1f)
                    {
                        currentInteractable.Interact(gameObject);
                        ResetHoldState();
                    }
                }
                else
                {
                    ResetHoldState();
                }
            }
            // 일반 클릭형 상호작용 (단발성 E키)
            else
            {
                ResetHoldState();

                if (KeyBindings.Down(GameAction.Interact))
                {
                    currentInteractable.Interact(gameObject);
                }
            }
        }

        /// <summary>
        /// 나무/돌을 캐는 동안 일정 간격으로 때리는 연출 + 지금 캐고 있는 대상 흔들기 (처음 누르는 순간 바로 한 번).
        /// 손(1/2/3 슬롯)에 곡괭이를 들고 있으면 곡괭이로 내려찍고, 아니면 맨손 주먹.
        /// </summary>
        private void UpdateGatherPunch()
        {
            // 기름 웅덩이: 몸을 숙였다 폈다 하며 손 펌프 손잡이를 누른다 (펌프/기름 연출은 OilWellRig)
            if (currentInteractable is CraftingSystem.SpecialResourceNode well && !well.IsDepleted
                && well.Item != null && well.Item.itemID == CraftingSystem.ItemIds.Oil)
            {
                if (Time.time < _nextGatherPunch)
                    return;
                if (_weapon == null)
                    _weapon = GetComponent<Combat.WeaponController>();
                if (_weapon == null || !_weapon.isActiveAndEnabled)
                    return;
                _nextGatherPunch = Time.time + gatherPluckInterval;
                _weapon.PlayGatherPluck(well.transform);
                return;
            }

            // 풀/약초/선인장: 때리지 않고 몸을 숙여 뽑는다 (곡괭이·주먹 모션이 아니라 뽑는 동작)
            if (currentInteractable is CraftingSystem.GatherableProp plant && Combat.WeaponController.IsPluckItem(plant.ItemId))
            {
                if (Time.time < _nextGatherPunch)
                    return;
                if (_weapon == null)
                    _weapon = GetComponent<Combat.WeaponController>();
                if (_weapon == null || !_weapon.isActiveAndEnabled)
                    return;
                _nextGatherPunch = Time.time + gatherPluckInterval;
                _weapon.PlayGatherPluck(plant.transform);
                return;
            }

            // 나무/돌(GatherableProp) 또는 광물(구리/철/금/다이아 - SpecialResourceNode)
            Transform target = null;
            if (currentInteractable is CraftingSystem.GatherableProp prop && Combat.WeaponController.IsPunchGatherItem(prop.ItemId))
                target = prop.transform;
            else if (currentInteractable is CraftingSystem.SpecialResourceNode ore && ore.IsMineral && !ore.IsDepleted)
                target = ore.transform;
            if (target == null)
                return;
            if (Time.time < _nextGatherPunch)
                return;

            if (_weapon == null)
                _weapon = GetComponent<Combat.WeaponController>();
            if (_weapon == null || !_weapon.isActiveAndEnabled)
                return;

            if (_inventory == null)
                _inventory = GetComponent<CraftingSystem.PlayerInventory>();
            CraftingSystem.ItemData hand = _inventory != null ? _inventory.SelectedItem : null;
            // 곡괭이, 또는 나무를 벨 때의 도끼는 내려찍는 모션
            bool woodWithAxe = hand != null && Combat.WeaponController.IsAxe(hand.itemID)
                               && currentInteractable is CraftingSystem.GatherableProp wp && wp.ItemId == CraftingSystem.ItemIds.Wood;
            bool withPickaxe = hand != null && (Combat.WeaponController.IsPickaxe(hand.itemID) || woodWithAxe);

            _nextGatherPunch = Time.time + (withPickaxe ? gatherPickaxeInterval : gatherPunchInterval);
            _weapon.PlayGatherHit(target, withPickaxe);
        }

        private void ResetHoldState()
        {
            // E키를 뗐다가 다시 누르면 바로 첫 타격이 나가게 한다 (계속 누른 채 다음 나무로 넘어가면 간격 유지)
            if (!IsHolding)
                _nextGatherPunch = 0f;
            _holdTimer = 0f;
            IsHolding = false;
            HoldProgress01 = 0f;
        }

        private void Detect_Interactable()
        {
            int count = Physics.OverlapSphereNonAlloc(transform.position, interactRange, _overlaps, interactLayer);

            IInteractable closestInteractable = null;
            float closestDistance = float.MaxValue;
            int bestPriority = int.MinValue;

            // 우선순위가 높은 대상 먼저, 같으면 가장 가까운 대상 (예: 나무 옆의 풀보다 나무를 먼저 캔다)
            for (int i = 0; i < count; i++)
            {
                Collider col = _overlaps[i];
                if (col.TryGetComponent<IInteractable>(out var interactable))
                {
                    int priority = interactable is IInteractPriority p ? p.InteractPriority : 0;
                    float distance = Vector3.Distance(transform.position, col.transform.position);
                    if (priority > bestPriority || (priority == bestPriority && distance < closestDistance))
                    {
                        bestPriority = priority;
                        closestDistance = distance;
                        closestInteractable = interactable;
                    }
                }
            }

            if (!ReferenceEquals(closestInteractable, currentInteractable))
            {
                ResetHoldState();
            }

            currentInteractable = closestInteractable;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(transform.position, interactRange);
        }
    }
}