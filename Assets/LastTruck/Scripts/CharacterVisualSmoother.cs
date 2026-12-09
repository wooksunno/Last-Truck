using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 캐릭터 모델(보이는 몸)만 부드럽게 따라가게 한다. 충돌/이동/판정에 쓰는 루트는 건드리지 않는다.
    ///  - 방향: 루트가 휙 돌아도(꺾기, 자동 조준, 피격) 몸은 짧게(약 0.1초) 이어서 돈다.
    ///    무기 조준이 루트 방향을 바꿨다가 네트워크 틱이 한 프레임 되돌리면서 몸이 번쩍이던 것도 여기서 걸러진다.
    ///  - 높이: 턱이나 레일을 밟아 한 번에 툭 튀는 높이만 나눠서 올라간다 (완만한 언덕은 그대로라 발이 땅에 묻히지 않는다).
    ///  - 기울기: NetworkPlayerMovement가 정한 값(Lean)을 같이 적용한다.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-150)]   // 루트 방향이 다 정해진 뒤(LateUpdate), 무기/몸짓이 뼈를 만지기 전에
    public class CharacterVisualSmoother : MonoBehaviour
    {
        private const float TurnTime = 0.055f;        // 몸이 루트 방향을 따라가는 시간(초)
        private const float SnapTurnTime = 0.04f;     // 크게 휙 돌 때(조준/뒤돌기)는 조금 더 빠르게
        private const float SnapTurnAngle = 70f;
        private const float StepFreeSpeed = 2.5f;     // 이보다 빠르게 오르내리는 높이 변화만 "턱"으로 본다 (m/s)
        private const float StepTime = 0.07f;
        private const float MaxStepOffset = 0.3f;
        private const float TeleportDistance = 2.5f;

        private Transform _body;
        private Quaternion _baseRotation;
        private Vector3 _basePosition;
        private bool _hasPrevious;
        private Vector3 _previousRoot;
        private float _yaw, _yawVelocity;
        private float _stepOffset, _stepVelocity;

        /// <summary>몸 기울기 (x = 앞뒤, y = 좌우, 도).</summary>
        public Vector2 Lean { get; set; }
        /// <summary>땅에 서 있는가 (공중에서는 높이를 그대로 보여 준다).</summary>
        public bool Grounded { get; set; }
        /// <summary>true면 루트를 그대로 따라간다 (트럭 탑승 등).</summary>
        public bool Rigid { get; set; }

        /// <summary>body: 루트의 자식인 캐릭터 모델. 루트 자신이면 만들지 않는다 (null).</summary>
        public static CharacterVisualSmoother For(GameObject root, Transform body)
        {
            if (body == null || body == root.transform) return null;
            CharacterVisualSmoother s = root.GetComponent<CharacterVisualSmoother>();
            if (s == null) s = root.AddComponent<CharacterVisualSmoother>();
            if (s._body != body)
            {
                s._body = body;
                s._baseRotation = body.localRotation;
                s._basePosition = body.localPosition;
                s._hasPrevious = false;
            }
            return s;
        }

        private void LateUpdate()
        {
            if (_body == null) return;

            Vector3 root = transform.position;
            float rootYaw = transform.eulerAngles.y;
            float dt = Time.deltaTime;

            if (!_hasPrevious || Rigid || (root - _previousRoot).sqrMagnitude > TeleportDistance * TeleportDistance)
            {
                _hasPrevious = true;
                _yaw = rootYaw;
                _yawVelocity = 0f;
                _stepOffset = 0f;
                _stepVelocity = 0f;
            }
            else if (dt > 0f)
            {
                float turn = Mathf.Abs(Mathf.DeltaAngle(_yaw, rootYaw)) > SnapTurnAngle ? SnapTurnTime : TurnTime;
                _yaw = Mathf.SmoothDampAngle(_yaw, rootYaw, ref _yawVelocity, turn, Mathf.Infinity, dt);

                if (Grounded)
                {
                    float rise = root.y - _previousRoot.y;
                    float free = StepFreeSpeed * dt;
                    _stepOffset = Mathf.Clamp(_stepOffset - (rise - Mathf.Clamp(rise, -free, free)), -MaxStepOffset, MaxStepOffset);
                }
                _stepOffset = Mathf.SmoothDamp(_stepOffset, 0f, ref _stepVelocity, StepTime, Mathf.Infinity, dt);
            }
            _previousRoot = root;

            _body.localRotation = Quaternion.Euler(0f, Mathf.DeltaAngle(rootYaw, _yaw), 0f) * _baseRotation * Quaternion.Euler(Lean.x, 0f, Lean.y);
            _body.localPosition = _basePosition + Vector3.up * _stepOffset;
        }
    }
}
