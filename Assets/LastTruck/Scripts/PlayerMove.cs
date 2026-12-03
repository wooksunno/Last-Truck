using UnityEngine;

namespace LastTruck
{
    public class PlayerMove : MonoBehaviour
    {
        [Header("Settings")]
        [SerializeField] private float speed = 5f;
        public new Rigidbody rigidbody;
        public Transform cameraTransform;
        public Behaviour cinemachineInputController;

        [Header("지형 이동 보정")]
        [Tooltip("자동으로 넘어갈 수 있는 턱 높이(m). 철도 레일(받침목 포함 최대 약 0.42m)을 넘을 수 있는 높이")]
        [SerializeField] private float stepHeight = 0.45f;
        [Tooltip("걸어서 오를 수 있는 최대 경사(도)")]
        [SerializeField] private float maxSlopeAngle = 50f;
        [SerializeField] private float groundCheckDistance = 0.3f;
        [SerializeField] private LayerMask groundMask = ~0;

        [Header("점프 (싱글플레이. 멀티플레이는 NetworkPlayerMovement)")]
        [SerializeField] private KeyCode jumpKey = KeyCode.Space;
        [Tooltip("점프할 때 위로 주는 속도 (m/s).")]
        [SerializeField] private float jumpVelocity = 4.7f;
        [Tooltip("올라갈 때 중력 배수. 클수록 점프가 짧고 묵직해진다 (점프 높이는 그대로 유지된다)")]
        [SerializeField] private float jumpRiseGravity = 2.6f;
        [Tooltip("내려올 때 중력 배수. 올라갈 때보다 크게 해서 둥둥 뜨는 느낌을 없앤다")]
        [SerializeField] private float jumpFallGravity = 3.6f;
        [Tooltip("점프할 때 재생할 애니메이터 상태 이름.")]
        [SerializeField] private string jumpStateName = "Jumping Up";

        private bool _jumpRequested;
        private bool _jumping;
        private float _jumpStartTime;

        private CapsuleCollider _capsule;
        private bool _grounded;
        private Vector3 _groundNormal = Vector3.up;

        private float hAxis;
        private float vAxis;
        private bool wDown;

        private Vector3 moveVec;
        private Animator anim;
        private Character character;

        private bool _movementLocked;
        private float _speedMultiplier = 1f;

        private bool _isCursorUnlocked = false;
        private bool _mapCursor;   // 미니맵 표시 설정이 커서를 원한다

        private bool _isUIOpen = false;
        public bool IsUIOpen
        {
            get => _isUIOpen;
            set
            {
                _isUIOpen = value;
                UpdateCursorState();
            }
        }

        public void SetMovementLocked(bool locked)
        {
            _movementLocked = locked;
        }

        public void SetSpeedMultiplier(float multiplier)
        {
            _speedMultiplier = Mathf.Max(0f, multiplier);
        }

        // 멀티플레이 캐릭터(NetworkPlayerMovement가 붙은 프리팹)는 이동/회전/애니메이션을 네트워크 쪽이 처리한다.
        // 이 스크립트는 다른 스크립트(무기, 트럭 탑승 등)가 쓰는 창구 역할만 한다.
        private bool _networkControlled;
        private float _facingTime = float.NegativeInfinity;
        private Quaternion _pendingFacing;

        // 조준 요청은 한 프레임에 한 번 오지만 네트워크 틱은 한 프레임에 여러 번 돌 수 있으므로,
        // 마지막 요청 후 이 시간 동안은 계속 같은 방향을 보낸다 (조준 중 떨림 방지).
        private const float FacingHoldSeconds = 0.12f;

        /// <summary>멀티플레이 캐릭터면 true (이동은 LastTruck.Networking.NetworkPlayerMovement가 담당).</summary>
        public bool IsNetworkControlled => _networkControlled;

        // ---- 수영 (물 판정·깊이 규칙은 SwimWater, 멀티플레이는 NetworkPlayerMovement) ----
        private LastTruck.Networking.NetworkPlayerMovement _netMove;
        private bool _swimming;
        private bool _hasWater;
        private float _waterDepth;
        private float _waterSurface;
        private SwimWater.IgnoreState _waterIgnore;
        private bool _swimUpHeld;   // 깊은 물에서 스페이스바를 누르고 있다 (떠오르기)
        private bool _shownSwimming;
        private float _nextRippleTime;
        private const float SwimClimbSpeed = 3f;

        /// <summary>지금 깊은 물에 있는가 (싱글/멀티 모두). 깊은 물에서는 무기·낚시를 쓸 수 없다. 모션은 땅과 같은 걷기/달리기.</summary>
        public bool IsSwimming => _networkControlled ? (_netMove != null && _netMove.IsSwimming) : _swimming;

        /// <summary>이동 입력을 막아야 하는가 (UI가 열려 있거나 다른 스크립트가 잠금). 멀티플레이 입력에도 반영된다.</summary>
        public bool IsMovementBlocked => _movementLocked || IsUIOpen || IsStunned;

        private float _stunUntil;
        private Vector3 _knockVelocity;

        /// <summary>피격 경직 중인가 (이동/공격 불가).</summary>
        public bool IsStunned => Time.time < _stunUntil;

        /// <summary>지정한 시간(초) 동안 움직이지 못하게 한다. 겹치면 더 긴 쪽이 적용된다.</summary>
        public void Stun(float seconds)
        {
            if (seconds > 0f) _stunUntil = Mathf.Max(_stunUntil, Time.time + seconds);
        }

        /// <summary>피격 시 뒤로 밀려나는 속도(m/s, 수평). 빠르게 줄어든다. 싱글플레이 이동에만 적용.</summary>
        public void Knockback(Vector3 velocity)
        {
            velocity.y = 0f;
            _knockVelocity = velocity;
            _knockDecel = 18f;
        }

        private float _knockDecel = 18f;

        /// <summary>
        /// 크게 튕겨 나간다 (달리는 트럭에서 내릴 때). 수평 속도는 천천히 줄고, y만큼 위로 살짝 뜬다.
        /// 싱글플레이 이동에만 적용 (멀티플레이는 NetworkPlayerMovement.Fling).
        /// </summary>
        public void Fling(Vector3 velocity)
        {
            _knockVelocity = new Vector3(velocity.x, 0f, velocity.z);
            _knockDecel = 9f;
            if (velocity.y > 0.1f && rigidbody != null)
            {
                _jumping = true;
                _jumpStartTime = Time.time;
                rigidbody.useGravity = true;
#if UNITY_6000_0_OR_NEWER
                Vector3 v = rigidbody.linearVelocity; v.y = Mathf.Min(velocity.y, LaunchVelocity); rigidbody.linearVelocity = v;
#else
                Vector3 v = rigidbody.velocity; v.y = Mathf.Min(velocity.y, LaunchVelocity); rigidbody.velocity = v;
#endif
            }
        }

        /// <summary>이동 속도 배율 (능력/상태 효과 × 짐 무게). 멀티플레이 이동에도 반영된다.</summary>
        public float SpeedMultiplier => _speedMultiplier * LoadMultiplier * WeatherDirector.PlayerSpeedScale   // 비가 오면 느려진다
                                                                                                * CraftingSystem.PlayerArmor.SpeedScaleOfTier(CraftingSystem.PlayerArmor.LocalTier);   // 무거운 갑옷은 느리다

        [Header("짐 무게")]
        [Tooltip("켜면 아이템을 많이 들수록 느려진다. 기본은 꺼짐 (아이템을 많이 들어도 느려지지 않는다).")]
        [SerializeField] private bool applyLoadSlowdown = false;
        [Tooltip("인벤토리 아이템이 이 개수 이하면 느려지지 않는다.")]
        [SerializeField] private int loadFreeItems = 10;
        [Tooltip("인벤토리가 가득 찼을 때의 이동 속도 배율 (너무 느려지지 않게 0.8 정도).")]
        [Range(0.5f, 1f)] [SerializeField] private float fullLoadSpeedMultiplier = 0.8f;

        private CraftingSystem.PlayerInventory _loadInventory;
        private bool _loadInventorySearched;

        /// <summary>
        /// 들고 있는 아이템 개수에 따른 속도 배율. loadFreeItems개까지는 1, 인벤토리가 가득 차면 fullLoadSpeedMultiplier.
        /// (가득 = 칸 수 × 재료 한 칸 최대 개수)
        /// </summary>
        public float LoadMultiplier
        {
            get
            {
                if (!applyLoadSlowdown)
                    return 1f;   // 짐 무게로 느려지는 기능은 꺼져 있다

                if (!_loadInventorySearched)
                {
                    _loadInventory = GetComponent<CraftingSystem.PlayerInventory>();
                    _loadInventorySearched = true;
                }
                if (_loadInventory == null)
                    return 1f;

                int total = 0;
                var slots = _loadInventory.Slots;
                for (int i = 0; i < slots.Count; i++)
                    if (!slots[i].IsEmpty) total += slots[i].count;

                int perSlot = _loadInventory.Inventory.RawStackLimit > 0 ? _loadInventory.Inventory.RawStackLimit : 20;
                int capacity = Mathf.Max(loadFreeItems + 1, _loadInventory.MaxSlots * perSlot);
                float load = Mathf.Clamp01((total - loadFreeItems) / (float)(capacity - loadFreeItems));
                return Mathf.Lerp(1f, fullLoadSpeedMultiplier, load);
            }
        }

        private LastTruck.Networking.NetworkPlayer _networkPlayer;

        /// <summary>멀티플레이에서 내 캐릭터인가.</summary>
        private bool IsLocalNetworkPlayer
        {
            get
            {
                if (_networkPlayer == null) _networkPlayer = GetComponent<LastTruck.Networking.NetworkPlayer>();
                return _networkPlayer != null && _networkPlayer.IsLocal;
            }
        }

        private void Awake()
        {
            _netMove = GetComponent<LastTruck.Networking.NetworkPlayerMovement>();
            _networkControlled = _netMove != null;
        }

        /// <summary>
        /// 캐릭터가 바라보는 방향을 즉시 바꾼다 (무기 조준 등).
        /// 멀티플레이에서는 transform만 바꾸면 다음 네트워크 틱에 원래 방향으로 되돌아가므로,
        /// 이 함수를 통해 바꿔야 방향이 입력으로 호스트에게 전달되어 모두에게 동기화된다.
        /// </summary>
        public static void SetFacing(Transform target, Quaternion rotation)
        {
            if (target == null) return;
            target.rotation = rotation;

            PlayerMove move = target.GetComponent<PlayerMove>();
            if (move == null) return;

            if (move._networkControlled)
            {
                move._pendingFacing = rotation;
                move._facingTime = Time.unscaledTime;
            }
            else if (move.rigidbody != null)
            {
                move.rigidbody.MoveRotation(rotation);
            }
        }

        /// <summary>네트워크 입력을 만들 때 호출: 최근(조준 중)에 요청된 방향이 있으면 돌려준다.</summary>
        public bool TryConsumeFacing(out Quaternion rotation)
        {
            rotation = _pendingFacing;
            return Time.unscaledTime - _facingTime <= FacingHoldSeconds;
        }

        private void Start()
        {
            TruckStabilizer.IgnoreCharacter(gameObject);   // 트럭이 캐릭터를 밟거나 겹쳐서 튕겨 날아가지 않게

            // 멀티플레이: 이동은 네트워크가 하므로 커서/카메라 입력 설정만 내 캐릭터에 한다.
            if (_networkControlled)
            {
                if (IsLocalNetworkPlayer) SetupCursorAndCamera();
                return;
            }

            anim = GetComponentInChildren<Animator>();
            character = GetComponent<Character>();

            if (rigidbody == null)
            {
                rigidbody = GetComponent<Rigidbody>();
            }

            if (rigidbody != null)
            {
                rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
                rigidbody.constraints = RigidbodyConstraints.FreezeRotation;
                // 벽/다른 물체와 겹쳤을 때 밀어내는 속도를 낮춰서 튕겨 나가지 않게 한다 (기본 10m/s)
                rigidbody.maxDepenetrationVelocity = 2.5f;
                rigidbody.collisionDetectionMode = CollisionDetectionMode.Continuous;
            }

            // 마찰 0 재질: 벽/경사면/메시 이음새에 몸이 달라붙어 멈추는 현상 방지
            _capsule = GetComponent<CapsuleCollider>();
            if (_capsule != null && _capsule.sharedMaterial == null)
            {
                _capsule.sharedMaterial = new PhysicsMaterial("PlayerFrictionless")
                {
                    dynamicFriction = 0f,
                    staticFriction = 0f,
                    frictionCombine = PhysicsMaterialCombine.Minimum,
                    bounceCombine = PhysicsMaterialCombine.Minimum
                };
            }
            SwimWater.KeepIgnoring(_capsule, ref _waterIgnore);   // 몸이 수면을 통과해 물에 들어간다

            SetupCursorAndCamera();
            SyncSpeedFromCharacter();
        }

        private void SetupCursorAndCamera()
        {
            if (cameraTransform == null && Camera.main != null)
            {
                cameraTransform = Camera.main.transform;
            }

            if (cinemachineInputController == null)
            {
                var components = FindObjectsOfType<Behaviour>();
                foreach (var comp in components)
                {
                    if (comp != null && comp.GetType().Name.Contains("CinemachineInput"))
                    {
                        cinemachineInputController = comp;
                        break;
                    }
                }
            }

            _isCursorUnlocked = false;
            UpdateCursorState();
        }

        private void OnEnable()
        {
            SyncSpeedFromCharacter();
            // 멀티플레이 다른 사람 캐릭터는 내 커서를 건드리지 않는다.
            if (_networkControlled && !IsLocalNetworkPlayer) return;
            UpdateCursorState();
        }

        private void OnDisable()
        {
            // 트럭 탑승 등으로 꺼질 때 중력을 원래대로 돌려둔다 (땅 위에서는 중력을 꺼두므로)
            if (rigidbody != null) rigidbody.useGravity = true;
        }

        private void SyncSpeedFromCharacter()
        {
            if (character != null && character.CurrentMoveSpeed > 0)
            {
                speed = character.CurrentMoveSpeed;
            }
        }

        [Header("달리기")]
        [Tooltip("Shift를 누르고 있을 때 이동 속도 배율")]
        [SerializeField] private float sprintMultiplier = 1.6f;

        private const float MaxFallSpeed = 30f;
        private float _airFallSpeed;   // 공중에서 가장 빨랐던 낙하 속도 (착지 연출용)
        private SprintGate _sprintGate;   // Shift 연타 때 모션이 뒤집히지 않게 거르는 필터
        private float _nextDustTime;
        private float _sprintBlend;      // 0~1: 걷기 ↔ 달리기 속도가 서서히 바뀐다 (입력이 즉시 바뀌어도 속도는 부드럽게)
        private const float SprintBlendPerSecond = 6f;

        // 중력을 jumpRiseGravity배로 올려도 점프 높이가 같도록 이륙 속도를 √배수만큼 키운다
        private float LaunchVelocity => jumpVelocity * Mathf.Sqrt(Mathf.Max(1f, jumpRiseGravity));

        private void Update()
        {
            // 멀티플레이: 다른 사람 캐릭터(복제본)는 키보드를 읽지 않는다.
            if (_networkControlled && !IsLocalNetworkPlayer) return;

            // Left Alt 키로 자유 커서 / 시점 고정 토글
            if (Input.GetKeyDown(KeyCode.LeftAlt))
            {
                _isCursorUnlocked = !_isCursorUnlocked;
                UpdateCursorState();
            }

            // 미니맵 표시 설정(M)이 열려 있는 동안은 칩을 누를 수 있게 커서를 풀어 준다
            bool mapCursor = MinimapView.WantsCursor;
            if (mapCursor != _mapCursor)
            {
                _mapCursor = mapCursor;
                UpdateCursorState();
            }

            // UI가 켜져 있거나 이동이 잠긴 경우에만 이동 입력 차단
            bool shouldLockMovement = IsMovementBlocked;

            if (shouldLockMovement)
            {
                hAxis = 0f;
                vAxis = 0f;
                wDown = false;
            }
            else
            {
                hAxis = Input.GetAxisRaw("Horizontal");
                vAxis = Input.GetAxisRaw("Vertical");
                wDown = PlayerStamina.Sprinting;   // 이름은 wDown이지만 지금은 "달리기"다 (Shift + 스태미나가 남아 있을 때)
            }

            if (_networkControlled) return;

            if (!shouldLockMovement && Input.GetKeyDown(jumpKey)) _jumpRequested = true;
            _swimUpHeld = !shouldLockMovement && Input.GetKey(jumpKey);   // 깊은 물: 누르고 있으면 떠오르고 떼면 가라앉는다

            if (anim != null)
            {
                bool isMoving = (hAxis != 0 || vAxis != 0);
                anim.SetBool("isRun", isMoving);
                anim.SetBool("isWalk", false);

                // 달리기(Shift): 더 빠른 달리기 모션(Run Fast)이 있으면 그것을, 없으면 같은 달리기 모션을 빠르게 재생한다.
                // Shift를 눌렀다 뗐다 연타해도 달리기 모션이 끊겨 뒤틀리지 않게 상태를 잠깐 유지하고, 재생 속도도 부드럽게 바꾼다.
                bool sprinting = _sprintGate.Update(isMoving && wDown) && isMoving;
                anim.SetBool("isSprint", sprinting);
                anim.speed = _sprintGate.StepAnimSpeed(sprinting, Time.deltaTime);

                // 달리는 동안 발밑에 먼지가 인다 (깊은 물속에서는 먼지 없음)
                if (sprinting && _grounded && !_swimming && Time.time >= _nextDustTime)
                {
                    _nextDustTime = Time.time + 0.18f;
                    MovementDust.SprintPuff(transform.position, transform.forward);
                }

                // 땅에 붙어있으면(또는 헤엄치면) 점프/낙하 애니메이션 파라미터 해제
                if ((_grounded && !_jumping) || _swimming)
                {
                    anim.SetBool("isJumping", false);
                    anim.SetBool("isFalling", false);
                }

                UpdateSwimEffects(isMoving);
            }
        }

        /// <summary>깊은 물에 뛰어들 때 물보라, 수면에 떠서 움직이는 동안 작은 물결. 멀티플레이는 NetworkPlayerMovement.Render가 같은 일을 한다.</summary>
        private void UpdateSwimEffects(bool isMoving)
        {
            Vector3 surface = new Vector3(transform.position.x, _waterSurface, transform.position.z);
            if (_swimming && !_shownSwimming)
            {
#if UNITY_6000_0_OR_NEWER
                float vy = rigidbody != null ? rigidbody.linearVelocity.y : 0f;
#else
                float vy = rigidbody != null ? rigidbody.velocity.y : 0f;
#endif
                MovementDust.Splash(surface, Mathf.Clamp(-vy / 5f, 0.6f, 2f));
            }
            _shownSwimming = _swimming;
            // 수면에 떠 있을 때만 (바닥을 걸을 때는 물결 없음)
            if (_swimming && isMoving && _waterDepth <= SwimWater.FloatDepth + 0.3f && Time.time >= _nextRippleTime)
            {
                _nextRippleTime = Time.time + 0.28f;
                MovementDust.Splash(surface + transform.forward * 0.35f, 0.35f);
            }
        }

        /// <summary>
        /// 카메라 및 마우스 커서 상태 제어
        /// </summary>
        public void UpdateCursorState()
        {
            bool unlockCursor = _isCursorUnlocked || _isUIOpen || _mapCursor;

            if (unlockCursor)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                SetCinemachineInputEnabled(false); // 카메라 회전 입력 차단
            }
            else
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                SetCinemachineInputEnabled(true); // 카메라 회전 입력 허용
            }
        }

        private void SetCinemachineInputEnabled(bool isEnabled)
        {
            if (cinemachineInputController != null)
            {
                cinemachineInputController.enabled = isEnabled;
            }
        }

        private void FixedUpdate()
        {
            if (_networkControlled) return;
            if (cameraTransform == null || rigidbody == null) return;

            Vector3 camForward = cameraTransform.forward;
            Vector3 camRight = cameraTransform.right;

            camForward.y = 0f;
            camRight.y = 0f;

            if (camForward.sqrMagnitude > 0.001f) camForward.Normalize();
            if (camRight.sqrMagnitude > 0.001f) camRight.Normalize();

            moveVec = (camForward * vAxis + camRight * hAxis);

            if (moveVec.sqrMagnitude > 1f)
            {
                moveVec.Normalize();
            }

            // Shift = 달리기 (이전에는 Shift가 0.3배 느린 걷기였다). 활/화염방사 중 감속 등은 _speedMultiplier로 그대로 적용된다
            _sprintBlend = Mathf.MoveTowards(_sprintBlend, wDown ? 1f : 0f, SprintBlendPerSecond * Time.fixedDeltaTime);
            float currentSpeed = speed * Mathf.Lerp(1f, sprintMultiplier, _sprintBlend) * SpeedMultiplier;

            // 물: 발이 물에 얼마나 잠겼는지 보고 느려진다 (헤엄 / 물속 걷기)
            SwimWater.KeepIgnoring(_capsule, ref _waterIgnore);
            Vector3 feet = FeetPosition(out float bodyRadius);
            _hasWater = SwimWater.TrySample(feet, transform, out _waterDepth, out _waterSurface);
            if (_swimming) currentSpeed *= SwimWater.SwimSpeedScale;
            else if (_hasWater && _waterDepth >= SwimWater.WadeDepth) currentSpeed *= SwimWater.WadeSpeedScale;

            Vector3 targetVelocity = moveVec * currentSpeed;

            bool wasGrounded = _grounded;
            CheckGround();

            // 착지 카메라 연출: 공중에서 가장 빨랐던 낙하 속도를 기억했다가 땅에 닿는 순간 알린다
#if UNITY_6000_0_OR_NEWER
            float vyNow = rigidbody.linearVelocity.y;
#else
            float vyNow = rigidbody.velocity.y;
#endif

            // 깊은 물: 스페이스바를 누르고 있으면 떠오르고, 떼면 천천히 가라앉아 바닥을 걷는다. 물가 턱이면 올려 준다 (점프 없음)
            bool climbing = _swimming && _hasWater && moveVec.sqrMagnitude > 0.001f &&
                            SwimWater.TryFindLedge(feet, moveVec.normalized, _waterSurface, bodyRadius + 0.35f, transform, out _);
            _swimming = SwimWater.NextSwimState(_swimming, _hasWater, _waterDepth, _grounded, climbing);
            if (_swimming)
            {
                _jumping = false;
                _jumpRequested = false;
                _airFallSpeed = 0f;   // 물에 빠질 때의 낙하 속도로 물가에 나와서 착지 연출이 나오지 않게
                rigidbody.useGravity = false;
                targetVelocity.y = climbing ? SwimClimbSpeed : SwimWater.SwimVerticalVelocity(vyNow, _waterDepth, _swimUpHeld, Time.fixedDeltaTime);
                if (_grounded && !climbing && targetVelocity.y <= 0f)
                {
                    // 물 바닥을 걸을 때는 땅처럼 경사를 따라 걷는다
                    Vector3 flat = new Vector3(targetVelocity.x, 0f, targetVelocity.z);
                    targetVelocity = Vector3.ProjectOnPlane(flat, _groundNormal).normalized * flat.magnitude - _groundNormal * 0.5f;
                }
                if (_knockVelocity.sqrMagnitude > 0.0001f)
                {
                    targetVelocity += _knockVelocity;
                    _knockVelocity = Vector3.MoveTowards(_knockVelocity, Vector3.zero, _knockDecel * Time.fixedDeltaTime);
                }
#if UNITY_6000_0_OR_NEWER
                rigidbody.linearVelocity = targetVelocity;
#else
                rigidbody.velocity = targetVelocity;
#endif
                if (moveVec.sqrMagnitude > 0.001f)
                    rigidbody.MoveRotation(Quaternion.Slerp(rigidbody.rotation, Quaternion.LookRotation(moveVec), Time.fixedDeltaTime * 15f));
                return;
            }
            if (_grounded)
            {
                if (!wasGrounded && _airFallSpeed > 3.5f)
                {
                    CameraEffects.NotifyLanded(_airFallSpeed);
                    MovementDust.Landing(transform.position, _airFallSpeed);
                }
                _airFallSpeed = 0f;
            }
            else
            {
                _airFallSpeed = Mathf.Max(_airFallSpeed, -vyNow);
            }

            // 점프 직후 잠깐은 땅에 붙이지 않는다 (붙이면 바로 다시 땅으로 끌려 내려옴)
            if (_jumping && _grounded && Time.time - _jumpStartTime > 0.15f) _jumping = false;

            // 착지하면 점프 모션을 바로 끝낸다 (점프 클립이 실제 체공 시간보다 길어서 땅에 닿은 뒤에도 남아 있었다)
            if (_jumpAnimActive && _grounded && Time.time - _jumpStartTime > 0.15f)
            {
                _jumpAnimActive = false;
                if (anim != null && HasAnimParam(JumpLandHash)) anim.SetTrigger(JumpLandHash);
            }

            if (_jumpRequested)
            {
                _jumpRequested = false;
                if (_grounded && !_jumping)
                {
                    _jumping = true;
                    _jumpStartTime = Time.time;
                    targetVelocity.y = LaunchVelocity;
                    rigidbody.useGravity = true;
                    PlayJumpAnimation();

                    // 애니메이터에 점프 시작 전달
                    if (anim != null)
                    {
                        anim.SetBool("isJumping", true);
                        anim.SetBool("isFalling", false);
                    }

#if UNITY_6000_0_OR_NEWER
                    rigidbody.linearVelocity = targetVelocity;
#else
            rigidbody.velocity = targetVelocity;
#endif
                    return;
                }
            }

            if (_grounded && !_jumping)
            {
                // 땅 위: 경사면을 따라 이동하고, 마찰 0이어도 미끄러지지 않도록 중력 대신 땅에 붙여준다
                rigidbody.useGravity = false;
                targetVelocity = Vector3.ProjectOnPlane(targetVelocity, _groundNormal).normalized * targetVelocity.magnitude;
                targetVelocity -= _groundNormal * 1.5f;

                if (moveVec.sqrMagnitude > 0.001f)
                {
                    TryStepUp(moveVec.normalized);
                }
            }
            else
            {
                rigidbody.useGravity = true;

#if UNITY_6000_0_OR_NEWER
                float currentY = rigidbody.linearVelocity.y;
#else
        float currentY = rigidbody.velocity.y;
#endif
                // 점프 중에도 위로 가는 속도는 점프 속도를 넘지 못하게 한다.
                // (벽 모서리에 끼면 충돌 해소가 위로 밀어내는 속도를 매 프레임 더해서 하늘로 날아가던 문제)
                // 중력을 더 세게: 기본 중력(useGravity)에 배수만큼 더 얹는다. 올라갈 때보다 내려올 때 더 세게 끌어당긴다
                float gScale = currentY > 0f ? jumpRiseGravity : jumpFallGravity;
                currentY += Physics.gravity.y * (gScale - 1f) * Time.fixedDeltaTime;

                targetVelocity.y = _jumping ? Mathf.Clamp(currentY, -MaxFallSpeed, LaunchVelocity) : Mathf.Clamp(currentY, -MaxFallSpeed, 0f);

                // 공중에서 아래로 떨어지는 중(Y 속도가 음수)일 때 낙하 애니메이션 파라미터 켜기
                if (anim != null && !(_grounded))
                {
                    if (currentY < -0.1f)
                    {
                        anim.SetBool("isJumping", false);
                        anim.SetBool("isFalling", true);
                    }
                }
            }

            // 피격으로 밀려나는 속도 (빠르게 감소)
            if (_knockVelocity.sqrMagnitude > 0.0001f)
            {
                targetVelocity += _knockVelocity;
                _knockVelocity = Vector3.MoveTowards(_knockVelocity, Vector3.zero, (_grounded ? _knockDecel : _knockDecel * 0.3f) * Time.fixedDeltaTime);
            }

            // Unity 버전 호환성 지원 (linearVelocity / velocity)
#if UNITY_6000_0_OR_NEWER
            rigidbody.linearVelocity = targetVelocity;
#else
    rigidbody.velocity = targetVelocity;
#endif

            if (moveVec.sqrMagnitude > 0.001f)
            {
                Quaternion targetRotation = Quaternion.LookRotation(moveVec);
                rigidbody.MoveRotation(Quaternion.Slerp(rigidbody.rotation, targetRotation, Time.fixedDeltaTime * 15f));
            }
        }

        private static readonly int JumpLandHash = Animator.StringToHash("jumpLand");
        private bool _jumpAnimActive;

        private bool HasAnimParam(int hash)
        {
            foreach (AnimatorControllerParameter p in anim.parameters)
                if (p.nameHash == hash) return true;
            return false;
        }

        private void PlayJumpAnimation()
        {
            if (anim == null || string.IsNullOrEmpty(jumpStateName)) return;
            int hash = Animator.StringToHash(jumpStateName);
            if (!anim.HasState(0, hash)) return;
            if (HasAnimParam(JumpLandHash)) anim.ResetTrigger(JumpLandHash);
            anim.CrossFadeInFixedTime(hash, 0.05f, 0);
            _jumpAnimActive = true;
        }

        // 캡슐 아래쪽 구의 중심 (월드 좌표)
        private Vector3 CapsuleBottomCenter(out float radius)
        {
            float scaleXZ = Mathf.Max(Mathf.Abs(transform.lossyScale.x), Mathf.Abs(transform.lossyScale.z));
            radius = _capsule.radius * scaleXZ;
            float halfHeight = Mathf.Max(_capsule.height * 0.5f * Mathf.Abs(transform.lossyScale.y), radius);
            return transform.TransformPoint(_capsule.center) - Vector3.up * (halfHeight - radius);
        }

        // 발바닥 위치 (캡슐 맨 아래). 캡슐이 없으면 루트 위치.
        private Vector3 FeetPosition(out float radius)
        {
            radius = 0.4f;
            if (_capsule == null) return transform.position;
            return CapsuleBottomCenter(out radius) - Vector3.up * radius;
        }

        private void CheckGround()
        {
            _grounded = false;
            _groundNormal = Vector3.up;
            if (_capsule == null) return;

            Vector3 bottom = CapsuleBottomCenter(out float radius);
            Vector3 origin = bottom + Vector3.up * 0.1f;
            if (Physics.SphereCast(origin, radius * 0.9f, Vector3.down, out RaycastHit hit,
                    0.1f + groundCheckDistance, groundMask, QueryTriggerInteraction.Ignore)
                && hit.collider != _capsule
                && !SwimWater.IsWater(hit.collider)   // 수면은 딛고 설 수 없다 (몸이 통과해 물에 들어간다)
                && Vector3.Angle(hit.normal, Vector3.up) <= maxSlopeAngle)
            {
                _grounded = true;

                // 경사 방향은 발 정중앙 바로 아래 지점 기준으로 잰다.
                // 구체가 레일·돌 모서리에 걸쳐 닿으면 모서리의 기울어진 면이 잡혀서 몸을 위로 띄우기 때문.
                if (Physics.Raycast(bottom + Vector3.up * 0.1f, Vector3.down, out RaycastHit center,
                        radius + 0.1f + groundCheckDistance, groundMask, QueryTriggerInteraction.Ignore)
                    && center.collider != _capsule
                    && Vector3.Angle(center.normal, Vector3.up) <= maxSlopeAngle)
                {
                    _groundNormal = center.normal;
                }
            }
        }

        // 앞이 낮은 턱(stepHeight 이하)으로 막혀 있으면 그 위로 살짝 올려준다
        private void TryStepUp(Vector3 dir)
        {
            if (_capsule == null) return;

            Vector3 bottom = CapsuleBottomCenter(out float radius);
            Vector3 foot = bottom - Vector3.up * radius;
            float probe = radius + 0.15f;

            // 발 높이에서 앞이 막혔는지 (걸을 수 없는 급경사/벽면)
            if (!Physics.Raycast(foot + Vector3.up * 0.05f, dir, out RaycastHit wall, probe, groundMask, QueryTriggerInteraction.Ignore))
                return;
            if (wall.collider == _capsule || SwimWater.IsWater(wall.collider) || Vector3.Angle(wall.normal, Vector3.up) <= maxSlopeAngle)
                return;

            // 턱 높이 위로는 비어 있는지
            if (Physics.Raycast(foot + Vector3.up * stepHeight, dir, probe, groundMask, QueryTriggerInteraction.Ignore))
                return;

            // 턱 윗면 높이 찾기
            Vector3 down = foot + Vector3.up * stepHeight + dir * probe;
            if (Physics.Raycast(down, Vector3.down, out RaycastHit top, stepHeight, groundMask, QueryTriggerInteraction.Ignore)
                && !SwimWater.IsWater(top.collider)   // 물속을 걷다가 수면 위로 올려지지 않게
                && Vector3.Angle(top.normal, Vector3.up) <= maxSlopeAngle)
            {
                float rise = top.point.y - foot.y;
                if (rise > 0.01f && rise <= stepHeight)
                {
                    rigidbody.position += Vector3.up * (rise + 0.02f);
                }
            }
        }
    }
}