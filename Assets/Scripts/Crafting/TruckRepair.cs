using System.Collections.Generic;
using UnityEngine;

namespace CraftingSystem
{
    /// <summary>
    /// 수리 아이템을 손(1/2/3 슬롯)에 들고 손상된 트럭에서 E키를 꾹 누르면 아이템마다 정해진 만큼 내구도가 찬다 (아래 RepairItems 표).
    /// 수리 아이템은 RepairItemCost개 소모된다. 값은 아래 표에서 조정한다.
    ///
    /// 수리공 고유 능력 (PlayerAbility_Mechanic): 누르는 시간 감소 / 수리 아이템 소모량 감소 (최소 1개).
    /// (야간 정비는 팀 논의 후 연결 예정 - CharacterAbilityController.TryUseNightRepair)
    /// </summary>
    public class TruckRepair : MonoBehaviour
    {
        private const float RepairHoldSeconds = 10f;
        /// <summary>능력 없이 수리할 때 누르는 시간 (수리공 게이지에 "기본 위치" 눈금을 그릴 때 쓴다).</summary>
        public const float BaseRepairHoldSeconds = RepairHoldSeconds;
        private const int RepairItemCost = 1;   // 수리 1회에 쓰는 수리 아이템 개수 (수리공은 능력으로 줄어든다, 최소 1개)

        /// <summary>수리 아이템 → 한 번에 차는 내구도 (트럭 최대 내구도 600 기준으로 약 12% / 22% / 40%).</summary>
        private static readonly Dictionary<string, float> RepairItems = new Dictionary<string, float>
        {
            { ItemIds.EmergencyPatchBoard, 70f },
            { ItemIds.WeldingKit, 130f },
            { ItemIds.HighTensionRepairPack, 240f },
        };

        /// <summary>한 번에 찰 수 있는 최대치 (호스트가 요청을 받을 때 확인).</summary>
        public const float MaxRepairAmount = 240f;

        /// <summary>이 수리 아이템으로 차는 내구도 (수리 아이템이 아니면 0).</summary>
        public static float RepairAmountOf(string itemId) =>
            !string.IsNullOrEmpty(itemId) && RepairItems.TryGetValue(itemId, out float amount) ? amount : 0f;

        private LastTruck.TruckInformation _info;
        private PlayerInventory _player;

        private void Awake()
        {
            _info = GetComponent<LastTruck.TruckInformation>();
        }

        public float CurrentRepairHoldSeconds =>
            TryGetHeldRepairItem(out _, out float seconds) ? seconds : 0f;

        private LastTruck.CharacterAbilityController _ability;

        /// <summary>내 캐릭터의 고유 능력 (멀티플레이: 내 캐릭터).</summary>
        private LastTruck.CharacterAbilityController Ability
        {
            get
            {
                if (_ability == null)
                    _ability = LastTruck.Networking.LocalPlayerLookup.AbilityController;
                return _ability;
            }
        }

        /// <summary>수리 1회에 필요한 수리 아이템 개수 (수리공 할인 반영).</summary>
        private int RepairCost => Ability != null ? Mathf.Max(1, Ability.GetCalculatedRepairCost(RepairItemCost)) : RepairItemCost;

private bool TryGetHeldRepairItem(out ItemData item, out float seconds)
        {
            item = null;
            seconds = 0f;

            if (_info == null || _info.CurrentDurability >= _info.MaxDurability)
                return false;

            if (_player == null)
                _player = LastTruck.Networking.LocalPlayerLookup.Inventory; // 멀티플레이: 내 캐릭터의 가방
            if (_player == null)
                return false;

            InventorySlot hand = _player.SelectedSlot;
            if (hand == null || hand.IsEmpty || hand.item == null)
                return false;

            if (!RepairItems.ContainsKey(hand.item.itemID))
                return false;

            if (_player.GetItemCount(hand.item) < RepairCost)
                return false;

            item = hand.item;
            seconds = Ability != null ? Ability.GetCalculatedRepairTime(RepairHoldSeconds) : RepairHoldSeconds;   // 수리공: 수리 시간 감소
            return true;
        }

        public bool TryRepair(GameObject player)
        {
            if (!TryGetHeldRepairItem(out ItemData item, out _))
                return false;

            PlayerInventory inventory = player != null ? player.GetComponent<PlayerInventory>() : null;
            if (inventory == null)
                inventory = _player;
            int cost = RepairCost;   // 수리공: 수리 아이템 소모량 감소
            if (inventory == null || inventory.GetItemCount(item) < cost || !inventory.ConsumeHeld(item, cost))
                return false;

            // 멀티플레이: 내구도는 호스트가 관리하므로 수리도 호스트에게 요청한다 (싱글/호스트는 바로 수리).
            float amount = RepairAmountOf(item.itemID);
            if (!LastTruck.Networking.NetworkTruck.RequestRepair(amount))
                _info.Repair(amount);
            Debug.Log($"[TruckRepair] 트럭이 수리되었습니다. ({item.itemName} x{cost} 사용) 내구도: {_info.CurrentDurability}/{_info.MaxDurability}");
            if (cost != RepairItemCost)
                LastTruck.AbilityDebug.Report(Ability != null ? Ability.CharacterName : null, "repair", $"수리공 할인으로 수리 아이템 {RepairItemCost}개 → {cost}개 사용");
            return true;
        }
    }
}
