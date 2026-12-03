using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 수영 연출 (보이기만 하는 부분, 모든 화면). 이동 스크립트(PlayerMove / NetworkPlayerMovement)가 매 프레임 <see cref="Drive"/>로 상태를 알려 준다.
    ///  - 애니메이터: 앞으로 헤엄(Swim) / 제자리 헤엄(SwimIdle) 상태로 바꾸고, 물에서 나오면 대기(Idle)로 돌려놓는다.
    ///  - 몸 눕히기: 애니메이션이 끝난 뒤(LateUpdate) 엉덩이 뼈를 가슴 높이를 중심으로 앞으로 돌려 몸 전체를 눕힌다.
    ///    (모델/루트를 돌리지 않으므로 충돌 캡슐과 루트에 애니메이터가 붙은 싱글플레이 캐릭터에서도 같이 동작)
    ///  - 물 표면 위아래 출렁임, 뛰어들 때 물보라, 움직이면 물결 자국, 제자리면 동그란 물결.
    ///  - 이 캐릭터의 충돌체가 물 표면을 밟지 않게 근처 물 콜라이더와의 충돌을 주기적으로 끈다.
    /// </summary>
    [DisallowMultipleComponent]
    public class SwimPresenter : MonoBehaviour
    {
        [Tooltip("앞으로 헤엄칠 때 몸이 앞으로 눕는 각도.")]
        [SerializeField] private float swimPitch = 68f;
        [Tooltip("몸을 눕힐 때 회전 중심 높이 (발에서 m, 가슴쯤). 이 점은 그대로 있고 머리는 앞으로, 다리는 뒤로 간다.")]
        [SerializeField] private float pivotHeight = 0.7f;
        [Tooltip("수영 모션이 1배속일 때 나아가는 속도 (m/s). 실제 속도 ÷ 이 값으로 팔 젓는 빠르기를 맞춘다.")]
        [SerializeField] private float swimClipSpeed = 2.4f;

        private static readonly int SwimHash = Animator.StringToHash("Swim");
        private static readonly int SwimIdleHash = Animator.StringToHash("SwimIdle");
        private static readonly int IdleHash = Animator.StringToHash("Idle");
        private static readonly int HitSmallHash = Animator.StringToHash("HitSmall");
        private static readonly int HitLargeHash = Animator.StringToHash("HitLarge");
        private static readonly int DyingHash = Animator.StringToHash("Dying");
        private static readonly int RunAnimMulHash = Animator.StringToHash("RunAnimMul");

        private Animator _animator;
        private Collider _body;
        private Transform _hips;
        private int _hasSwimStates = -1;
        private int _hasRunAnimMul = -1;
        private bool _swimAnimOn;

        private bool _swimming;
        private bool _moving;
        private float _pitchNow;
        private float _bobBlend;
        private float _animMul = 1f;

        /// <summary>발이 물 표면 아래 몇 m인가 (마지막 Drive 기준, 물이 없으면 0).</summary>
        public float Depth { get; private set; }
        public float SurfaceY { get; private set; }

        private SwimFx _fx;
        private bool _fxLoaded;
        private ParticleSystem _rippleTrail;
        private ParticleSystem _rippleIdle;
        private bool _wasInWater;
        private float _fallSpeed;
        private float _nextSplashTime;
        private float _nextIgnoreTime;

        /// <summary>캐릭터에 붙어 있는 연출기를 찾거나 새로 붙인다.</summary>
        public static SwimPresenter For(GameObject go)
        {
            SwimPresenter p = go.GetComponent<SwimPresenter>();
            return p != null ? p : go.AddComponent<SwimPresenter>();
        }

        private void Awake()
        {
            _animator = GetComponentInChildren<Animator>();
            _body = GetComponent<CharacterController>();
            if (_body == null) _body = GetComponent<CapsuleCollider>();
            if (_animator != null && _animator.isHuman) _hips = _animator.GetBoneTransform(HumanBodyBones.Hips);
            IgnoreWater();
        }

        /// <summary>물 표면 충돌 끄기 (청크가 다시 켜지면 풀리므로 주기적으로 다시 건다).</summary>
        private void IgnoreWater()
        {
            _nextIgnoreTime = Time.time + 0.5f;
            WaterSurfaces.IgnoreFor(_body, transform.position, 40f);
        }

        /// <summary>
        /// 매 프레임: alive = 살아 있고 트럭에 타 있지 않다, swimming = 헤엄치는 중, horizontalSpeed = 수평 속도(m/s),
        /// verticalSpeed = 위아래 속도, jumpAnim = 점프 모션 재생 중 (그동안은 수영 모션으로 바꾸지 않는다).
        /// </summary>
        public void Drive(bool alive, bool swimming, float horizontalSpeed, float verticalSpeed, bool jumpAnim)
        {
            if (Time.time >= _nextIgnoreTime) IgnoreWater();

            Depth = WaterSurfaces.Depth(transform.position, out float surfaceY);
            SurfaceY = surfaceY;
            _swimming = alive && swimming;
            _moving = _swimming && horizontalSpeed > 0.5f;

            UpdateAnimation(jumpAnim, horizontalSpeed);
            UpdateFx(alive, horizontalSpeed > 0.3f, verticalSpeed);
        }

        private void UpdateAnimation(bool jumpAnim, float horizontalSpeed)
        {
            if (_animator == null) return;
            if (_hasSwimStates < 0) _hasSwimStates = _animator.HasState(0, SwimHash) && _animator.HasState(0, SwimIdleHash) ? 1 : 0;
            if (_hasSwimStates == 0) return;
            if (_hasRunAnimMul < 0)
            {
                _hasRunAnimMul = 0;
                foreach (AnimatorControllerParameter p in _animator.parameters)
                    if (p.nameHash == RunAnimMulHash) _hasRunAnimMul = 1;
            }

            bool inTransition = _animator.IsInTransition(0);
            int current = inTransition ? _animator.GetNextAnimatorStateInfo(0).shortNameHash : _animator.GetCurrentAnimatorStateInfo(0).shortNameHash;
            bool reacting = current == HitSmallHash || current == HitLargeHash || current == DyingHash;

            if (_swimming && !jumpAnim)
            {
                int want = _moving ? SwimHash : SwimIdleHash;
                if (current != want && !reacting) _animator.CrossFadeInFixedTime(want, _swimAnimOn ? 0.35f : 0.25f, 0);
                _swimAnimOn = true;

                // 팔 젓는 빠르기 = 헤엄 속도 (Swim 상태의 재생 배율 파라미터)
                if (_hasRunAnimMul == 1)
                {
                    float target = _moving ? Mathf.Clamp(horizontalSpeed / Mathf.Max(0.1f, swimClipSpeed), 0.7f, 1.8f) : 1f;
                    _animMul = Mathf.MoveTowards(_animMul, target, 4f * Time.deltaTime);
                    _animator.SetFloat(RunAnimMulHash, _animMul);
                }
                _animator.speed = 1f;
            }
            else if (_swimAnimOn)
            {
                _swimAnimOn = false;
                _animMul = 1f;
                if (_hasRunAnimMul == 1) _animator.SetFloat(RunAnimMulHash, 1f);
                if (current == SwimHash || current == SwimIdleHash) _animator.CrossFadeInFixedTime(IdleHash, 0.25f, 0);
            }
        }

        private void UpdateFx(bool alive, bool moving, float verticalSpeed)
        {
            bool inWater = alive && Depth > 0.12f;
            if (!_wasInWater) _fallSpeed = Mathf.Max(0f, -verticalSpeed);

            if (!_fxLoaded)
            {
                _fxLoaded = true;
                _fx = Resources.Load<SwimFx>("Water/SwimFx");
            }
            if (_fx == null) { _wasInWater = inWater; return; }

            Vector3 surface = new Vector3(transform.position.x, SurfaceY + 0.03f, transform.position.z);
            if (inWater && !_wasInWater && Time.time >= _nextSplashTime && (_fallSpeed > 2.5f || Depth > 0.6f))
            {
                _nextSplashTime = Time.time + 0.6f;
                _fx.Splash(surface, Mathf.Clamp(_fallSpeed / 8f, 0.35f, 1f));
            }
            _wasInWater = inWater;

            if (_rippleTrail == null && _fx.rippleTrail != null) _rippleTrail = _fx.Spawn(_fx.rippleTrail, transform, 0.45f);
            if (_rippleIdle == null && _fx.rippleIdle != null) _rippleIdle = _fx.Spawn(_fx.rippleIdle, transform, 0.7f);
            SetEmitting(_rippleTrail, inWater && moving, surface);
            SetEmitting(_rippleIdle, inWater && _swimming && !moving, surface);
        }

        private static void SetEmitting(ParticleSystem ps, bool on, Vector3 at)
        {
            if (ps == null) return;
            if (on) ps.transform.position = at;
            if (on && !ps.isEmitting) ps.Play(true);
            else if (!on && ps.isEmitting) ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        // 애니메이션이 자세를 다 쓴 뒤에 몸 전체(엉덩이 뼈)를 눕히고 출렁이게 한다
        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            _pitchNow = Mathf.Lerp(_pitchNow, _moving ? swimPitch : 0f, 1f - Mathf.Exp(-4.5f * dt));
            _bobBlend = Mathf.Lerp(_bobBlend, _swimming ? 1f : 0f, 1f - Mathf.Exp(-4f * dt));
            if (_hips == null || (_pitchNow < 0.05f && _bobBlend < 0.01f)) return;

            Vector3 right = transform.right;
            Quaternion tilt = Quaternion.AngleAxis(_pitchNow, right);
            Vector3 pivot = transform.position + Vector3.up * pivotHeight;
            float bob = _bobBlend * (_moving ? Mathf.Sin(Time.time * 6.5f) * 0.025f : Mathf.Sin(Time.time * 2.2f) * 0.05f);

            _hips.SetPositionAndRotation(pivot + tilt * (_hips.position - pivot) + Vector3.up * bob, tilt * _hips.rotation);
        }

        private void OnDisable()
        {
            if (_rippleTrail != null) _rippleTrail.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (_rippleIdle != null) _rippleIdle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }
}
