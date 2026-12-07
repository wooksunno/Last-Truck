using Fusion;
using Unity.Cinemachine;
using UnityEngine;

namespace LastTruck.Networking
{
    /// <summary>
    /// 멀티플레이 트럭 (NetworkGameState 프리팹에 같이 붙는다. 트럭 자체는 씬에 있는 기존 트럭을 그대로 쓴다).
    ///
    /// 좌석
    ///  - 0번 = 운전석(항상 1명), 1~3번 = 동승석. 먼저 타는 사람이 운전석, 운전석이 차 있으면 동승석.
    ///  - 탄 사람의 캐릭터는 숨기고(모델/충돌 끔) 트럭 좌석 위치에 붙여 둔다. 카메라는 트럭을 따라간다.
    ///  - E: 내리기 / L: 라이트(운전자) / F: 운전석이 비었을 때 동승자가 운전석으로 이동.
    ///  - 죽거나 나간 사람의 좌석은 자동으로 비운다.
    ///
    /// 운전
    ///  - 트럭 물리(WheelCollider)는 호스트에서만 돈다. 운전자의 조작(앞뒤/좌우/브레이크)은 네트워크 입력으로 호스트에 가고,
    ///    호스트가 TruckMove에 넣어 움직인다.
    ///  - 호스트는 매 틱 트럭 위치/회전을 보내고, 클라이언트는 트럭을 물리 없이(kinematic) 그 값으로 부드럽게 옮긴다.
    ///  - 라이트 상태도 모두에게 동기화된다. 내구도는 NetworkGameState가 동기화한다 (0이면 운전 불가).
    /// </summary>
    public class NetworkTruck : NetworkBehaviour
    {
        #region 인스펙터

        [Tooltip("이 거리(트럭 중심 기준, m) 안에 있어야 탈 수 있다 (호스트가 확인).")]
        [SerializeField] private float boardDistance = 8f;

        [Tooltip("타고 나서/바꾸고 나서 이 시간(초) 동안은 내리기 키를 무시한다 (탈 때 누른 E가 바로 내리기로 처리되지 않게).")]
        [SerializeField] private float exitCooldown = 0.4f;

        [Tooltip("여러 명이 내릴 때 겹치지 않게 벌리는 간격(m).")]
        [SerializeField] private float exitSpacing = 1.2f;

        [Tooltip("클라이언트 화면의 트럭이 이 거리(m) 이상 어긋나면 부드럽게 옮기지 않고 바로 맞춘다.")]
        [SerializeField] private float snapDistance = 8f;

        [Tooltip("클라이언트 화면에서 트럭을 따라가는 부드러움 (클수록 빠르게 따라감, 작을수록 부드럽지만 늦음).")]
        [SerializeField] private float clientSmoothing = 18f;

        [Header("운전자 화면 보정 (클라이언트가 운전할 때)")]
        [Tooltip("클라이언트 운전자 화면에서는 트럭을 핑만큼 앞으로 내다봐서 그린다 (조작이 바로 반응하는 것처럼 보이게). 판정은 호스트 그대로.")]
        [SerializeField] private bool predictForDriver = true;
        [Tooltip("내다보는 최대 시간(초). 핑이 매우 높아도 이 이상은 앞당기지 않는다 (급정거 때 튀는 것 방지).")]
        [SerializeField] private float maxPredictSeconds = 0.35f;

        #endregion

        #region 네트워크 상태

        public const int SeatCount = 4;
        public const int DriverSeat = 0;

        [Networked, Capacity(SeatCount)] private NetworkArray<PlayerRef> Seats => default;
        [Networked] public Vector3 TruckPosition { get; set; }
        [Networked] public Quaternion TruckRotation { get; set; }
        [Networked] public NetworkBool HasPose { get; set; }
        [Networked, OnChangedRender(nameof(OnLightsRender))] public NetworkBool LightsOn { get; set; }
        [Networked] public Vector3 TruckVelocity { get; set; }
        [Networked] public Vector3 TruckAngularVelocity { get; set; }

        // 트럭 파츠(자리별 아이템 번호+1, 0 = 없음) / 강화 레벨 / 포탑 방향. 호스트가 TruckUpgradeState 값을 그대로 쓴다.
        public const int TurretSeat = 1;
        [Networked, Capacity(CraftingSystem.TruckUpgradeRules.SlotCount)] private NetworkArray<int> PartItems => default;
        [Networked, Capacity(CraftingSystem.TruckUpgradeRules.StatCount)] private NetworkArray<int> UpgradeLevels => default;
        [Networked] private int UpgradeRevision { get; set; }
        [Networked] public float TurretYaw { get; set; }
        [Networked] public float TurretPitch { get; set; }

        #endregion

        #region 정적 조회

        public static NetworkTruck Instance { get; private set; }

        public static bool IsReady => Instance != null && Instance.Object != null && Instance.Object.IsValid;

        /// <summary>이 플레이어가 앉은 좌석 번호 (-1 = 안 탐).</summary>
        public static int SeatOfPlayer(PlayerRef player) => IsReady ? Instance.SeatOf(player) : -1;

        /// <summary>트럭에 타 있는가.</summary>
        public static bool IsSeated(PlayerRef player) => SeatOfPlayer(player) >= 0;

        /// <summary>좌석 위치 (탄 캐릭터를 붙여 둘 곳).</summary>
        public static bool TryGetSeatPose(out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (!IsReady || !Instance.FindTruck()) return false;

            Transform seat = Instance._truck.seatPoint != null ? Instance._truck.seatPoint : Instance._truck.transform;
            position = seat.position;
            rotation = Quaternion.Euler(0f, seat.eulerAngles.y, 0f);
            return true;
        }

        /// <summary>이 플레이어의 좌석 위치. 포탑 사수는 포탑 위에 서 있고(모두에게 보임), 나머지는 운전석 안.</summary>
        public static bool TryGetSeatPose(PlayerRef player, out Vector3 position, out Quaternion rotation)
        {
            if (SeatOfPlayer(player) == TurretSeat && CraftingSystem.TruckTurret.Instance != null &&
                CraftingSystem.TruckTurret.Instance.TryGetStandPose(out position, out rotation))
                return true;

            // 좌석마다 앉을 자리(트럭 프리팹의 SeatPose_번호 = 엉덩이가 놓일 위치). 없으면 예전처럼 한 점(seatPoint).
            int seat = SeatOfPlayer(player);
            if (seat >= 0 && IsReady && Instance.FindTruck())
            {
                Transform pose = Instance._truck.transform.Find("SeatPose_" + seat);
                if (pose != null)
                {
                    position = pose.position;
                    rotation = Quaternion.Euler(0f, pose.eulerAngles.y, 0f);
                    return true;
                }
            }
            return TryGetSeatPose(out position, out rotation);
        }

        /// <summary>포탑 위에 서 있는가 (포탑 사수 자리 + 포탑이 달려 있음).</summary>
        public static bool IsOnTurret(PlayerRef player) =>
            SeatOfPlayer(player) == TurretSeat && Instance.HasTurret;

        /// <summary>트럭 Transform (없으면 null).</summary>
        public static Transform TruckTransform => IsReady && Instance.FindTruck() ? Instance._truck.transform : null;

        public int SeatOf(PlayerRef player)
        {
            if (player == PlayerRef.None) return -1;
            for (int i = 0; i < SeatCount; i++)
            {
                if (Seats[i] == player) return i;
            }
            return -1;
        }

        #endregion

        #region 씬 트럭 참조

        private TruckInteractable _truck;
        private TruckMove _move;
        private Rigidbody _rigidbody;
        private TruckLight _light;
        private TruckInformation _info;
        private Collider[] _truckColliders = new Collider[0];
        private bool _clientPhysicsDisabled;

        private bool FindTruck()
        {
            if (_truck != null) return true;

            _truck = FindFirstObjectByType<TruckInteractable>();
            if (_truck == null) return false;

            _move = _truck.truckController != null ? _truck.truckController : _truck.GetComponent<TruckMove>();
            _rigidbody = _truck.GetComponent<Rigidbody>();
            _light = _truck.lightController != null ? _truck.lightController : _truck.GetComponent<TruckLight>();
            _info = _truck.GetComponent<TruckInformation>();
            _truckColliders = _truck.GetComponentsInChildren<Collider>(true);
            return true;
        }

        #endregion

        #region 생명주기

        private int _localSeat = -1;
        private float _localSeatChangedTime;
        private Transform _savedCameraTarget;

        public override void Spawned()
        {
            Instance = this;
            FindTruck();

            if (HasStateAuthority)
            {
                // 방장 변경으로 이어받은 경우(Object.IsResume)에는 좌석/라이트 값을 그대로 둔다 (좌석은 이전 PlayerRef라서 따로 정리).
                if (!Object.IsResume)
                {
                    for (int i = 0; i < SeatCount; i++) Seats.Set(i, PlayerRef.None);
                    LightsOn = false;
                }
                _upgradeDirty = true;

                // 클라이언트였다가 방장이 된 경우: 꺼 두었던 트럭 물리를 다시 켠다.
                if (_rigidbody != null && _rigidbody.isKinematic) _rigidbody.isKinematic = false;
                if (_move != null) _move.useExternalInput = true;

                // 호스트: 물리 스텝 사이도 매 프레임 부드러운 위치를 쓰도록 보간을 켠다 (보내는 위치가 덜 튄다).
                if (_rigidbody != null) _rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            }

            OnLightsRender();
        }

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            if (_localSeat >= 0) RestoreCamera();
            _localSeat = -1;
            if (Instance == this) Instance = null;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        #endregion

        #region 호스트: 좌석 관리 + 운전

        public override void FixedUpdateNetwork()
        {
            if (!HasStateAuthority || !FindTruck()) return;

            ValidateSeats();
            ApplyDriverInput();
            WriteUpgrades();

            TruckPosition = _truck.transform.position;
            TruckRotation = _truck.transform.rotation;
            if (_rigidbody != null && !_rigidbody.isKinematic)
            {
                TruckVelocity = _rigidbody.linearVelocity;
                TruckAngularVelocity = _rigidbody.angularVelocity;
            }
            HasPose = true;
        }

        /// <summary>호스트: 이 사람을 트럭에서 내리게 한다 (나갔을 때 등).</summary>
        public void HostForceExit(PlayerRef player)
        {
            if (HasStateAuthority) HostExit(player);
        }

        /// <summary>
        /// 호스트(방장 변경 직후): 좌석에 남은 예전 PlayerRef를 모두 비우고, 앉아 있던 캐릭터는 트럭 옆에 내려놓는다
        /// (방장이 바뀌면 PlayerRef 번호가 새로 매겨져서 좌석 값이 맞지 않는다 → 모두 내린 뒤 다시 타게 한다).
        /// </summary>
        public void HostEjectAllAfterMigration(System.Collections.Generic.IReadOnlyDictionary<PlayerRef, NetworkPlayer> oldOwners)
        {
            if (!HasStateAuthority || !FindTruck()) return;
            for (int i = 0; i < SeatCount; i++)
            {
                PlayerRef old = Seats[i];
                if (old == PlayerRef.None) continue;
                Seats.Set(i, PlayerRef.None);
                if (oldOwners != null && oldOwners.TryGetValue(old, out NetworkPlayer character) && character != null)
                    MoveOut(character, i);
            }
            LightsOn = false;
        }

        /// <summary>죽었거나 나간 사람의 좌석을 비운다.</summary>
        private void ValidateSeats()
        {
            for (int i = 0; i < SeatCount; i++)
            {
                PlayerRef player = Seats[i];
                if (player == PlayerRef.None) continue;

                NetworkPlayer character = NetworkPlayer.Find(player);
                if (character == null || !character.IsAlive)
                {
                    Seats.Set(i, PlayerRef.None);
                    if (i == DriverSeat) LightsOn = false;
                    // 탄 채로 죽은 캐릭터는 트럭 밖으로 내려놓는다 (트럭 안에서 충돌이 다시 켜지면 트럭을 밀어낸다).
                    if (character != null) MoveOut(character, i);
                }
            }
        }

        private void ApplyDriverInput()
        {
            if (_move == null) return;

            PlayerRef driver = Seats[DriverSeat];
            bool broken = _info != null && _info.IsBroken;
            // 밤에는 운전할 수 없다 (좌석에는 앉아 있어도 트럭은 움직이지 않는다)
            bool canDrive = driver != PlayerRef.None && !broken && !GameManager.IsNight && NetworkGameState.AllowPlayerControl;

            if (!canDrive)
            {
                if (_move.isDriving) _move.isDriving = false; // 기존 하차 처리와 같이 바로 멈춘다
                if (_move.enabled) _move.enabled = false;
                return;
            }

            _move.useExternalInput = true;
            if (!_move.enabled) _move.enabled = true;
            if (!_move.isDriving) _move.isDriving = true;

            float throttle = 0f;
            float steer = 0f;
            bool brake = false;
            if (Runner.TryGetInputForPlayer(driver, out NetworkInputData input))
            {
                throttle = Mathf.Clamp(input.TruckThrottle, -1f, 1f);
                steer = Mathf.Clamp(input.TruckSteer, -1f, 1f);
                brake = input.Buttons.IsSet(NetworkInputButton.TruckBrake);
            }
            _move.SetExternalInput(throttle, steer, brake);
        }

        private void HostBoard(PlayerRef player)
        {
            if (!FindTruck() || SeatOf(player) >= 0) return;

            NetworkPlayer character = NetworkPlayer.Find(player);
            if (character == null || !character.IsAlive) return;

            if (HorizontalDistance(character.transform.position, _truck.transform.position) > boardDistance) return;

            int seat = -1;
            // 밤에는 운전석이 쓸모없으니, 포탑이 있으면 포탑 사수 자리부터 채운다
            if (GameManager.IsNight && HasTurret && Seats[TurretSeat] == PlayerRef.None)
            {
                seat = TurretSeat;
            }
            else if (Seats[DriverSeat] == PlayerRef.None)
            {
                seat = DriverSeat;
            }
            else
            {
                for (int i = 1; i < SeatCount; i++)
                {
                    if (Seats[i] == PlayerRef.None) { seat = i; break; }
                }
            }

            if (seat < 0)
            {
                RPC_Notify(player, "트럭 좌석이 모두 찼습니다.");
                return;
            }

            Seats.Set(seat, player);
        }

        private void HostExit(PlayerRef player)
        {
            int seat = SeatOf(player);
            if (seat < 0 || !FindTruck()) return;

            Seats.Set(seat, PlayerRef.None);
            if (seat == DriverSeat) LightsOn = false; // 기존 TruckLight.autoTurnOffOnExit와 같은 동작

            NetworkPlayer character = NetworkPlayer.Find(player);
            if (character != null) MoveOut(character, seat);
        }

        private void MoveOut(NetworkPlayer character, int seat)
        {
            Vector3 exit = GetExitPosition(seat);
            NetworkCharacterController controller = character.GetComponent<NetworkCharacterController>();
            if (controller != null)
            {
                controller.Velocity = Vector3.zero;
                controller.Teleport(exit, Quaternion.Euler(0f, _truck.transform.eulerAngles.y, 0f));
            }
            else
            {
                character.transform.position = exit;
            }

            // 달리는 트럭에서 내리면 그 속도대로 튕겨 나간다
            Vector3 fling = ExitFling(_truck.transform, _truck.GetComponent<Rigidbody>(), exit);
            if (fling != Vector3.zero && character.TryGetComponent(out NetworkPlayerMovement movement))
                movement.Fling(fling);
        }

        /// <summary>
        /// 달리는 트럭에서 내릴 때 캐릭터가 튕겨 나갈 속도 (멈춰 있으면 0).
        /// 트럭 속도의 대부분 + 내리는 쪽(바깥)으로 조금 + 빠를수록 위로 살짝 뜬다.
        /// </summary>
        public static Vector3 ExitFling(Transform truck, Rigidbody truckRb, Vector3 exitPosition)
        {
            if (truck == null || truckRb == null) return Vector3.zero;
            Vector3 v = truckRb.linearVelocity;
            v.y = 0f;
            float speed = v.magnitude;
            if (speed < 3f) return Vector3.zero;

            Vector3 side = exitPosition - truck.position;
            side.y = 0f;
            side = side.sqrMagnitude > 0.01f ? side.normalized : truck.right;
            Vector3 fling = v * 0.85f + side * Mathf.Min(4f, speed * 0.25f);
            fling.y = Mathf.Clamp(speed * 0.28f, 0f, 5f);
            return fling;
        }

        /// <summary>내릴 위치: 트럭의 Exit Point에서 좌석 번호만큼 뒤로 벌리고, 바닥 높이에 맞춘다.</summary>
        private Vector3 GetExitPosition(int seat)
        {
            Transform truck = _truck.transform;
            Vector3 basePosition = _truck.exitPoint != null ? _truck.exitPoint.position : truck.position + truck.right * 2.5f;
            Vector3 position = basePosition - truck.forward * (seat * exitSpacing);

            RaycastHit[] hits = Physics.RaycastAll(position + Vector3.up * 5f, Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore);
            float bestDistance = float.MaxValue;
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider.transform.IsChildOf(truck)) continue;
                if (hit.collider.GetComponentInParent<NetworkPlayer>() != null) continue;
                if (hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    position.y = hit.point.y + 0.05f;
                }
            }
            return position;
        }

        /// <summary>T: 포탑에 오르기 ↔ 포탑에서 좌석으로 (운전석이 비었고 낮이면 운전석, 아니면 빈 동승석).</summary>
        private void HostToggleTurret(PlayerRef player)
        {
            int seat = SeatOf(player);
            if (seat < 0 || !FindTruck()) return;

            if (seat == TurretSeat)
            {
                int target = -1;
                if (!GameManager.IsNight && Seats[DriverSeat] == PlayerRef.None) target = DriverSeat;
                else
                {
                    for (int i = 1; i < SeatCount; i++)
                        if (i != TurretSeat && Seats[i] == PlayerRef.None) { target = i; break; }
                }
                if (target < 0) { RPC_Notify(player, "옮겨 갈 빈 좌석이 없습니다."); return; }
                Seats.Set(TurretSeat, PlayerRef.None);
                Seats.Set(target, player);
                return;
            }

            if (!HasTurret) { RPC_Notify(player, "트럭에 포탑이 없습니다."); return; }
            if (Seats[TurretSeat] != PlayerRef.None) { RPC_Notify(player, "이미 다른 사람이 포탑을 잡고 있습니다."); return; }
            Seats.Set(seat, PlayerRef.None);
            Seats.Set(TurretSeat, player);
        }

        private void HostTakeDriverSeat(PlayerRef player)
        {
            int seat = SeatOf(player);
            if (seat <= DriverSeat || Seats[DriverSeat] != PlayerRef.None) return;
            Seats.Set(seat, PlayerRef.None);
            Seats.Set(DriverSeat, player);
        }

        #endregion

        #region 트럭 파츠 / 강화 / 포탑

        private CraftingSystem.TruckUpgradeState _upgrades;
        private CraftingSystem.TruckUpgradeState _subscribedUpgrades;
        private bool _upgradeDirty = true;
        private int _appliedUpgradeRevision = -1;

        private CraftingSystem.TruckUpgradeState Upgrades
        {
            get
            {
                if (_upgrades == null && FindTruck()) _upgrades = _truck.GetComponent<CraftingSystem.TruckUpgradeState>();
                return _upgrades;
            }
        }

        private bool HasTurret => Upgrades != null && Upgrades.HasTurret;

        private static CraftingSystem.TruckInventory FindTruckInventory() => FindFirstObjectByType<CraftingSystem.TruckInventory>();

        /// <summary>호스트: 파츠/강화가 바뀌었으면 네트워크 값으로 쓴다.</summary>
        private void WriteUpgrades()
        {
            var state = Upgrades;
            if (state == null) return;
            if (_subscribedUpgrades != state)
            {
                if (_subscribedUpgrades != null) _subscribedUpgrades.Changed -= MarkUpgradeDirty;
                _subscribedUpgrades = state;
                state.Changed += MarkUpgradeDirty;
                _upgradeDirty = true;
            }
            if (!_upgradeDirty) return;
            _upgradeDirty = false;

            var catalog = CraftingSystem.ItemCatalog.GetOrCreate();
            string[] parts = state.PartsCopy();
            for (int i = 0; i < parts.Length; i++)
            {
                var item = string.IsNullOrEmpty(parts[i]) ? null : catalog.GetItem(parts[i]);
                PartItems.Set(i, item != null ? ItemIndexLookup.IndexOf(item) + 1 : 0);
            }
            int[] levels = state.LevelsCopy();
            for (int i = 0; i < levels.Length; i++) UpgradeLevels.Set(i, levels[i]);
            UpgradeRevision++;
        }

        private void MarkUpgradeDirty() => _upgradeDirty = true;

        /// <summary>클라이언트: 호스트가 쓴 파츠/강화 값을 트럭에 넣는다.</summary>
        private void ReadUpgrades()
        {
            if (HasStateAuthority || UpgradeRevision == 0 || UpgradeRevision == _appliedUpgradeRevision || Upgrades == null) return;
            _appliedUpgradeRevision = UpgradeRevision;
            var parts = new string[CraftingSystem.TruckUpgradeRules.SlotCount];
            for (int i = 0; i < parts.Length; i++)
            {
                var item = ItemIndexLookup.ItemAt(PartItems[i] - 1);
                parts[i] = item != null ? item.itemID : null;
            }
            var levels = new int[CraftingSystem.TruckUpgradeRules.StatCount];
            for (int i = 0; i < levels.Length; i++) levels[i] = UpgradeLevels[i];
            Upgrades.SetState(parts, levels);
        }

        /// <summary>내가 바로 바꿔도 되는가 (싱글 또는 호스트). 아니면 호스트에게 요청한다.</summary>
        private static bool ApplyLocally => !GameLauncher.IsOnlineSession || !IsReady || Instance.HasStateAuthority;

        private static void Toast(string message)
        {
            if (!string.IsNullOrEmpty(message)) HudToast.Show(message);
        }

        /// <summary>트럭 보관함의 파츠를 장착 (UI에서 부른다).</summary>
        public static void InstallPart(CraftingSystem.ItemData part)
        {
            if (part == null) return;
            if (ApplyLocally)
            {
                var state = CraftingSystem.TruckUpgradeState.Instance;
                if (state == null) return;
                state.TryInstall(part, FindTruckInventory(), out string msg);
                Toast(msg);
                return;
            }
            int index = ItemIndexLookup.IndexOf(part);
            if (index >= 0) Instance.RPC_InstallPart(index);
        }

        public static void RemovePart(CraftingSystem.TruckPartSlot slot)
        {
            if (ApplyLocally)
            {
                var state = CraftingSystem.TruckUpgradeState.Instance;
                if (state == null) return;
                state.TryRemove(slot, FindTruckInventory(), out string msg);
                Toast(msg);
                return;
            }
            Instance.RPC_RemovePart((int)slot);
        }

        public static void Upgrade(CraftingSystem.TruckStat stat)
        {
            if (ApplyLocally)
            {
                var state = CraftingSystem.TruckUpgradeState.Instance;
                if (state == null) return;
                state.TryUpgrade(stat, FindTruckInventory(), out string msg);
                Toast(msg);
                return;
            }
            Instance.RPC_Upgrade((int)stat);
        }

        public static void SendTurretAim(float yaw, float pitch) { if (IsReady) Instance.RPC_TurretAim(yaw, pitch); }
        public static void SendTurretFire(Vector3 aimPoint) { if (IsReady) Instance.RPC_TurretFire(aimPoint); }
        public static void SendTurretCraftAmmo() { if (IsReady) Instance.RPC_TurretCraftAmmo(); }

        /// <summary>호스트: 포탑 발사 연출을 모두에게.</summary>
        public static void BroadcastTurretShot(Vector3 from, Vector3 to)
        {
            if (IsReady) Instance.RPC_TurretShot(from, to);
            else if (CraftingSystem.TruckTurret.Instance != null) CraftingSystem.TruckTurret.Instance.ShowShot(from, to);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_InstallPart(int itemIndex, RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_InstallPart), 15)) return;
            if (Upgrades == null) return;
            Upgrades.TryInstall(ItemIndexLookup.ItemAt(itemIndex), FindTruckInventory(), out string msg);
            RPC_Toast(SourceOf(info), msg ?? "");
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_RemovePart(int slot, RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_RemovePart), 15)) return;
            if (Upgrades == null || slot < 0 || slot >= CraftingSystem.TruckUpgradeRules.SlotCount) return;
            Upgrades.TryRemove((CraftingSystem.TruckPartSlot)slot, FindTruckInventory(), out string msg);
            RPC_Toast(SourceOf(info), msg ?? "");
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_Upgrade(int stat, RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_Upgrade), 15)) return;
            if (Upgrades == null || stat < 0 || stat >= CraftingSystem.TruckUpgradeRules.StatCount) return;
            Upgrades.TryUpgrade((CraftingSystem.TruckStat)stat, FindTruckInventory(), out string msg);
            RPC_Toast(SourceOf(info), msg ?? "");
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_TurretAim(float yaw, float pitch, RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_TurretAim), 60)) return;
            if (Seats[TurretSeat] != SourceOf(info)) return;
            TurretYaw = yaw;
            TurretPitch = Mathf.Clamp(pitch, -60f, 60f);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_TurretFire(Vector3 aimPoint, RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_TurretFire), 20)) return;
            PlayerRef source = SourceOf(info);
            if (Seats[TurretSeat] != source || CraftingSystem.TruckTurret.Instance == null) return;
            if (!CraftingSystem.TruckTurret.Instance.HostFire(aimPoint, out string msg) && !string.IsNullOrEmpty(msg))
                RPC_Toast(source, msg);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_TurretCraftAmmo(RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_TurretCraftAmmo), 15)) return;
            PlayerRef source = SourceOf(info);
            if (Seats[TurretSeat] != source || CraftingSystem.TruckTurret.Instance == null) return;
            CraftingSystem.TruckTurret.Instance.HostCraftAmmo(out string msg);
            RPC_Toast(source, msg ?? "");
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void RPC_TurretShot(Vector3 from, Vector3 to)
        {
            if (CraftingSystem.TruckTurret.Instance != null) CraftingSystem.TruckTurret.Instance.ShowShot(from, to);
        }

        /// <summary>호스트: 자동 포탑 발사 연출을 모두에게.</summary>
        public static void BroadcastAutoTurretShot(Vector3 from, Vector3 to)
        {
            if (IsReady) Instance.RPC_AutoTurretShot(from, to);
            else if (CraftingSystem.TruckAutoTurret.Instance != null) CraftingSystem.TruckAutoTurret.Instance.ShowShot(from, to);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void RPC_AutoTurretShot(Vector3 from, Vector3 to)
        {
            if (CraftingSystem.TruckAutoTurret.Instance != null) CraftingSystem.TruckAutoTurret.Instance.ShowShot(from, to);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void RPC_Toast([RpcTarget] PlayerRef target, string message) => Toast(message);

        #endregion

        #region 요청 RPC (클라이언트 → 호스트)

        /// <summary>트럭 상호작용(E)에서 부른다 (TruckInteractable).</summary>
        public static void RequestBoard()
        {
            if (!IsReady)
            {
                SystemUI.Alert("트럭", "트럭 동기화 오브젝트가 없습니다.\n메뉴 'LastTruck > Multiplayer > 1. 네트워크 프리팹 생성'을 다시 실행하세요.");
                return;
            }

            NetworkPlayer local = NetworkPlayer.Local;
            if (local == null || !local.IsAlive || Instance.SeatOf(local.Owner) >= 0) return;
            Instance.RPC_RequestBoard();
        }

        /// <summary>
        /// 트럭 수리(TruckRepair). 멀티플레이 클라이언트면 호스트에게 요청하고 true,
        /// 싱글/호스트면 false (호출한 쪽에서 바로 수리하면 호스트 값이 모두에게 동기화된다).
        /// </summary>
        public static bool RequestRepair(float amount)
        {
            if (!GameLauncher.IsOnlineSession || !IsReady || Instance.HasStateAuthority) return false;
            Instance.RPC_RequestRepair(amount);
            return true;
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_RequestRepair(float amount, RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_RequestRepair), 15)) return;
            if (float.IsNaN(amount)) return;
            amount = Mathf.Clamp(amount, 0f, CraftingSystem.TruckRepair.MaxRepairAmount);   // 정해진 양보다 많이 고칠 수 없다
            if (amount > 0f && FindTruck() && _info != null) _info.Repair(amount);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_RequestBoard(RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_RequestBoard), 15)) return;
            HostBoard(SourceOf(info));
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_RequestExit(RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_RequestExit), 15)) return;
            HostExit(SourceOf(info));
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_RequestDriverSeat(RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_RequestDriverSeat), 15)) return;
            HostTakeDriverSeat(SourceOf(info));
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_ToggleTurret(RpcInfo info = default) => HostToggleTurret(SourceOf(info));

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RPC_ToggleLights(RpcInfo info = default)
        {
            if (!RpcGuard.Allow(Runner, info.Source, nameof(RPC_ToggleLights), 15)) return;
            if (Seats[DriverSeat] == SourceOf(info)) LightsOn = !LightsOn;
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void RPC_Notify([RpcTarget] PlayerRef target, string message)
        {
            SystemUI.Alert("트럭", message);
        }

        /// <summary>RPC 보낸 사람. 호스트가 자기 자신에게 보낸 경우 Source가 비어 있을 수 있어 LocalPlayer로 본다.</summary>
        private PlayerRef SourceOf(RpcInfo info) => info.Source != PlayerRef.None ? info.Source : Runner.LocalPlayer;

        #endregion

        #region 모든 컴퓨터: 트럭 위치 / 라이트 / 내 좌석

        public override void Render()
        {
            if (!FindTruck()) return;
            ReadUpgrades();

            // 클라이언트: 트럭 물리를 끄고 호스트 위치를 따라간다 (스냅샷 보간으로 부드럽게).
            if (!HasStateAuthority && HasPose)
            {
                DisableClientPhysics();

                Vector3 position = TruckPosition;
                Quaternion rotation = TruckRotation;
                var interpolator = new NetworkBehaviourBufferInterpolator(this);
                if (interpolator.Valid)
                {
                    position = interpolator.Vector3(nameof(TruckPosition));
                    rotation = interpolator.Quaternion(nameof(TruckRotation));
                }

                // 운전자 화면 보정: 내가 (클라이언트로) 운전 중이면 핑 + 보간 지연만큼 앞을 내다봐서 그린다.
                // 판정/실제 위치는 호스트 것 그대로이고, 내 화면만 조작이 바로 반응하는 것처럼 보인다.
                if (predictForDriver && _localSeat == DriverSeat)
                {
                    float lookahead = PredictionSeconds();
                    if (lookahead > 0f)
                    {
                        position += TruckVelocity * lookahead;
                        Vector3 angular = TruckAngularVelocity * lookahead;
                        if (angular.sqrMagnitude > 0.000001f)
                            rotation = Quaternion.AngleAxis(angular.magnitude * Mathf.Rad2Deg, angular.normalized) * rotation;
                    }
                }

                Transform truck = _truck.transform;
                Vector3 previous = truck.position;
                if ((truck.position - position).sqrMagnitude > snapDistance * snapDistance)
                {
                    truck.SetPositionAndRotation(TruckPosition, TruckRotation);
                }
                else
                {
                    // 호스트 틱과 물리 스텝이 어긋나서 생기는 미세한 끊김을 한 번 더 걸러낸다.
                    float t = 1f - Mathf.Exp(-clientSmoothing * Time.deltaTime);
                    truck.SetPositionAndRotation(Vector3.Lerp(truck.position, position, t), Quaternion.Slerp(truck.rotation, rotation, t));
                }
                SpinClientWheels(truck, truck.position - previous);
            }
        }

        /// <summary>클라이언트 운전자가 내다볼 시간: 왕복 핑 + 보간 지연(약 2틱), maxPredictSeconds까지.</summary>
        private float PredictionSeconds()
        {
            if (Runner == null || Runner.IsServer) return 0f;
            double rtt = 0d;
            try { rtt = Runner.GetPlayerRtt(Runner.LocalPlayer); }
            catch { rtt = 0d; }
            float seconds = (float)rtt + Runner.DeltaTime * 2f;
            return Mathf.Clamp(seconds, 0f, maxPredictSeconds);
        }

        /// <summary>클라이언트: 물리가 없어서 바퀴가 멈춰 보이므로, 움직인 거리만큼 바퀴 모델을 굴린다 (차축 = 트럭 오른쪽 방향).</summary>
        private void SpinClientWheels(Transform truck, Vector3 moved)
        {
            if (_move == null || _move.wheels == null) return;
            float forward = Vector3.Dot(moved, truck.forward);
            if (Mathf.Abs(forward) < 0.0001f) return;

            foreach (TruckMove.Wheel wheel in _move.wheels)
            {
                if (wheel.wheelModel == null) continue;
                float radius = wheel.wheelCollider != null ? Mathf.Max(0.1f, wheel.wheelCollider.radius) : 0.4f;
                float degrees = forward / radius * Mathf.Rad2Deg;
                wheel.wheelModel.transform.Rotate(truck.right, degrees, Space.World);
            }
        }

        private void DisableClientPhysics()
        {
            if (_clientPhysicsDisabled) return;
            _clientPhysicsDisabled = true;

            if (_move != null)
            {
                _move.useExternalInput = true;
                _move.enabled = false;
            }
            if (_rigidbody != null)
            {
                _rigidbody.isKinematic = true;
                _rigidbody.interpolation = RigidbodyInterpolation.None;
            }
        }

        private void OnLightsRender()
        {
            if (!FindTruck() || _light == null) return;
            _light.SetLightState(LightsOn);
        }

        private void Update()
        {
            if (!IsReady || Instance != this) return;

            NetworkPlayer local = NetworkPlayer.Local;
            int seat = local != null ? SeatOf(local.Owner) : -1;
            if (seat != _localSeat)
            {
                int previous = _localSeat;
                _localSeat = seat;
                _localSeatChangedTime = Time.time;
                OnLocalSeatChanged(previous, seat);
            }

            // 동승석 1번 = 포탑 사수 (포탑이 있을 때)
            var turret = CraftingSystem.TruckTurret.Instance;
            if (turret != null)
            {
                if (seat == TurretSeat && HasTurret) turret.LocalGunnerUpdate();
                else if (turret.LocalGunning) turret.StopLocalGunner();
            }

            if (seat < 0 || Time.time - _localSeatChangedTime < exitCooldown) return;
            if (SystemUI.Instance != null && SystemUI.Instance.IsPopupVisible) return;
            if (ChatHud.IsTyping) return; // 채팅 입력 중

            if (KeyBindings.Down(GameAction.Interact))
            {
                RPC_RequestExit();
            }
            else if (seat == DriverSeat && KeyBindings.Down(GameAction.TruckLight))
            {
                RPC_ToggleLights();
            }
            else if (seat > DriverSeat && seat != TurretSeat && KeyBindings.Down(GameAction.DriverSeat) && Seats[DriverSeat] == PlayerRef.None)
            {
                RPC_RequestDriverSeat();
            }
            else if (KeyBindings.Down(GameAction.Turret) && (seat == TurretSeat || HasTurret))
            {
                RPC_ToggleTurret();
            }
        }

        /// <summary>내 좌석이 바뀌었다: 카메라를 트럭 ↔ 내 캐릭터로.</summary>
        private void OnLocalSeatChanged(int previous, int seat)
        {
            if (!FindTruck()) return;

            if (previous < 0 && seat >= 0) PointCamera(_truck.transform);
            else if (previous >= 0 && seat < 0) RestoreCamera();
        }

        private void PointCamera(Transform target)
        {
            foreach (CameraFollow follow in FindObjectsByType<CameraFollow>(FindObjectsSortMode.None))
            {
                if (_savedCameraTarget == null) _savedCameraTarget = follow.target;
                follow.target = target;
            }
            foreach (CinemachineCamera vcam in FindObjectsByType<CinemachineCamera>(FindObjectsSortMode.None))
            {
                vcam.Target.TrackingTarget = target;
            }
        }

        private void RestoreCamera()
        {
            NetworkPlayer local = NetworkPlayer.Local;
            Transform target = local != null ? local.transform : _savedCameraTarget;
            _savedCameraTarget = null;
            if (target == null) return;

            foreach (CameraFollow follow in FindObjectsByType<CameraFollow>(FindObjectsSortMode.None)) follow.target = target;
            foreach (CinemachineCamera vcam in FindObjectsByType<CinemachineCamera>(FindObjectsSortMode.None)) vcam.Target.TrackingTarget = target;
        }

        /// <summary>탄 동안 조작 안내.</summary>
        private void OnGUI()
        {
            if (_localSeat < 0 || !IsReady) return;
            if (_localSeat == TurretSeat && HasTurret) return;   // 포탑 사수 안내는 TruckTurret이 그린다

            string K(GameAction a) => KeyBindings.DisplayName(KeyBindings.Get(a));   // 설정 창에서 바꾼 키 이름
            string exitHint = $"   {K(GameAction.Interact)}: 내리기";
            string turretHint = HasTurret && Seats[TurretSeat] == PlayerRef.None ? $"   {K(GameAction.Turret)}: 포탑에 오르기" : "";
            string text = _localSeat == DriverSeat
                ? (GameManager.IsNight ? "밤에는 운전할 수 없습니다" + turretHint + exitHint
                    : $"운전 중   {K(GameAction.MoveForward)}/{K(GameAction.MoveBack)}: 전진·후진   {K(GameAction.MoveLeft)}/{K(GameAction.MoveRight)}: 핸들   {K(GameAction.Jump)}: 브레이크   {K(GameAction.TruckLight)}: 라이트" + turretHint + exitHint)
                : (Seats[DriverSeat] == PlayerRef.None ? $"동승 중   {K(GameAction.DriverSeat)}: 운전석으로 이동" + turretHint + exitHint : "동승 중" + turretHint + exitHint);

            var style = new GUIStyle(GUI.skin.box) { fontSize = Mathf.Max(14, Screen.height / 45), alignment = TextAnchor.MiddleCenter };
            style.normal.textColor = Color.white;
            Vector2 size = style.CalcSize(new GUIContent(text)) + new Vector2(24f, 12f);
            GUI.Box(new Rect((Screen.width - size.x) * 0.5f, Screen.height - size.y - 24f, size.x, size.y), text, style);
        }

        #endregion

        #region 도우미

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            a.y = 0f;
            b.y = 0f;
            return Vector3.Distance(a, b);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Instance = null;
        }

        #endregion
    }
}
