using Unity.Cinemachine;
using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 철도 레일/자갈길처럼 평평하지 않은 곳을 걸을 때 캐릭터의 높이(Y)가 잘게 튀면서 카메라가 같이 흔들리는 것을 막는다.
    /// 시네머신이 따라가는 대상을 부드러운 '중간 대상'으로 바꿔 두고, 세로(Y)를 천천히 따라가게 한다.
    /// 걷거나 달리면 중간 대상이 캐릭터보다 살짝 뒤처진다 → 캐릭터가 화면 가운데보다 앞서 나가고, 멈추거나 꺾으면 카메라가 부드럽게 따라온다.
    /// 트럭 탑승/하차처럼 다른 스크립트가 TrackingTarget을 바꿔도 알아서 새 대상을 이어받는다.
    /// </summary>
    [DefaultExecutionOrder(-200)]
    [RequireComponent(typeof(CinemachineCamera))]
    public class CameraTargetSmoother : MonoBehaviour
    {
        [SerializeField] private CinemachineCamera cam;
        [Tooltip("높이(Y)를 따라가는 데 걸리는 시간(초). 클수록 부드럽지만 언덕에서 카메라가 늦게 올라온다")]
        [SerializeField] private float verticalSmoothTime = 0.22f;
        [Tooltip("이보다 큰 높이 차이(텔레포트, 탑승 등)는 부드럽게 따라가지 않고 즉시 맞춘다(m)")]
        [SerializeField] private float snapDistance = 3f;

        [Header("움직일 때 캐릭터가 앞서 나가기")]
        [Tooltip("속도 1m/s마다 카메라가 뒤처지는 거리(m)")]
        [SerializeField] private float trailPerSpeed = 0.13f;
        [Tooltip("달리지 않을 때 가장 많이 뒤처지는 거리(m)")]
        [SerializeField] private float trailMaxWalk = 0.5f;
        [Tooltip("달릴 때 가장 많이 뒤처지는 거리(m)")]
        [SerializeField] private float trailMaxSprint = 1.25f;
        [Tooltip("움직이기 시작하거나 방향을 꺾을 때 뒤처지는 데 걸리는 시간(초)")]
        [SerializeField] private float trailTime = 0.38f;
        [Tooltip("멈췄을 때 카메라가 따라잡는 시간(초)")]
        [SerializeField] private float catchUpTime = 0.5f;

        private Transform _proxy;
        private Transform _real;
        private Transform _realParent;
        private bool _onTruck;
        private Vector3 _lastReal, _planarVelocity;
        private Vector3 _trail, _trailVelocity;
        private float _velocityY;

        /// <summary>카메라가 실제로 따라가는 대상 (캐릭터 또는 트럭). 시네머신이 보는 것은 이것을 부드럽게 따라가는 중간 대상이다.</summary>
        public Transform RealTarget => _real;

        /// <summary>대상의 가로 속도 (부드럽게 걸러 낸 값, m/s). 트럭에 타 있으면 0.</summary>
        public Vector3 PlanarVelocity => _onTruck ? Vector3.zero : _planarVelocity;

        private void Awake()
        {
            if (cam == null)
                cam = GetComponent<CinemachineCamera>();

            var go = new GameObject("CameraTargetProxy");
            _proxy = go.transform;
        }

        private void LateUpdate()
        {
            if (cam == null || _proxy == null)
                return;

            Transform current = cam.Target.TrackingTarget;
            if (current != _proxy)
            {
                // 다른 스크립트(탑승/하차 등)가 대상을 바꿨다 → 새 대상을 기억하고 위치를 즉시 맞춘다
                _real = current;
                _velocityY = 0f;
                if (_real != null)
                {
                    _proxy.position = _real.position;
                    ResetTrail(_real.position);
                }
                cam.Target.TrackingTarget = _proxy;
            }

            if (_real == null)
                return;

            Vector3 p = _real.position;
            float y = _proxy.position.y;
            if (Mathf.Abs(p.y - y) > snapDistance)
            {
                y = p.y;
                _velocityY = 0f;
            }
            else
            {
                y = Mathf.SmoothDamp(y, p.y, ref _velocityY, verticalSmoothTime);
            }

            UpdateTrail(p);
            _proxy.position = new Vector3(p.x + _trail.x, y, p.z + _trail.z);
        }

        /// <summary>움직이는 반대쪽으로 카메라 대상을 조금 뒤처지게 한다 (트럭 안/조준 중에는 가운데로).</summary>
        private void UpdateTrail(Vector3 p)
        {
            float dt = Time.deltaTime;
            if (dt <= 0.0001f) return;

            if (_real.parent != _realParent)
            {
                _realParent = _real.parent;
                _onTruck = _real.GetComponentInParent<TruckMove>() != null;
            }

            Vector3 d = p - _lastReal;
            d.y = 0f;
            _lastReal = p;
            if (d.magnitude > snapDistance)
            {
                ResetTrail(p);   // 순간이동
                return;
            }
            _planarVelocity = Vector3.Lerp(_planarVelocity, d / dt, 1f - Mathf.Exp(-12f * dt));

            Vector3 target = Vector3.zero;
            if (!_onTruck && !CameraEffects.IsAiming && !CameraEffects.IsZooming)
                target = Vector3.ClampMagnitude(-_planarVelocity * trailPerSpeed, Mathf.Lerp(trailMaxWalk, trailMaxSprint, CameraEffects.SprintLevel));

            float time = target.sqrMagnitude < _trail.sqrMagnitude * 0.25f ? catchUpTime : trailTime;
            _trail = Vector3.SmoothDamp(_trail, target, ref _trailVelocity, time, Mathf.Infinity, dt);
        }

        private void ResetTrail(Vector3 p)
        {
            _lastReal = p;
            _planarVelocity = _trail = _trailVelocity = Vector3.zero;
            _realParent = _real != null ? _real.parent : null;
            _onTruck = _real != null && _real.GetComponentInParent<TruckMove>() != null;
        }

        private void OnDisable()
        {
            // 이 컴포넌트를 끄면 원래 대상을 시네머신에 돌려준다
            if (cam != null && _proxy != null && cam.Target.TrackingTarget == _proxy && _real != null)
                cam.Target.TrackingTarget = _real;
            _real = null;
        }

        private void OnDestroy()
        {
            if (_proxy != null)
                Destroy(_proxy.gameObject);
        }
    }
}
