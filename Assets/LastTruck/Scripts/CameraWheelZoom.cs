using Unity.Cinemachine;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace LastTruck
{
    /// <summary>
    /// 마우스 휠 카메라 줌 (모든 마우스에서 같은 느낌).
    ///
    /// 마우스마다 휠 한 칸의 값이 다르다 (120 / 1 / 고해상도 휠은 한 칸이 여러 번에 나눠 들어옴).
    /// 그래서 값의 "크기"는 버리고 "방향"만 본다: 휠 한 칸 = 줌 한 단계.
    /// 한 칸이 여러 이벤트로 쪼개져 들어오는 마우스를 위해, 같은 방향 입력은 짧은 시간(stepInterval) 안에 한 단계로 묶는다.
    ///
    /// 기존 Cinemachine Input Axis Controller의 "Orbit Scale"(휠) 입력은 이 스크립트가 끄고,
    /// CinemachineOrbitalFollow.RadialAxis 값을 직접 부드럽게 바꾼다. 줌 최소/최대 범위(Range)는 카메라 설정 그대로 쓴다.
    /// 씬 수정 없이 게임 시작 시 자동으로 붙는다.
    /// </summary>
    public class CameraWheelZoom : MonoBehaviour
    {
        /// <summary>
        /// 휠 줌을 쓸지. 지금은 휠을 핫바 슬롯 바꾸기(PlayerInventory)에 쓰므로 끈다:
        /// 카메라 거리는 시작 거리(가장 멀리)로 고정되고, Cinemachine의 휠 입력도 계속 꺼 둔다.
        /// </summary>
        public static bool ZoomEnabled = false;

        [Tooltip("최소 ~ 최대 줌을 몇 칸에 오가는지 (작을수록 조금만 돌려도 크게 변함)")]
        [SerializeField] private int stepsFullRange = 3;
        [Tooltip("같은 방향 휠 입력을 한 칸으로 묶는 시간(초)")]
        [SerializeField] private float stepInterval = 0.025f;
        [Tooltip("목표 줌까지 따라가는 속도 (작을수록 부드럽게 미끄러짐)")]
        [SerializeField] private float smoothSpeed = 7f;
        [Tooltip("게임 시작(카메라를 처음 찾았을 때) 가장 멀리 떨어진 상태로 시작")]
        [SerializeField] private bool startFullyZoomedOut = true;
        [Tooltip("휠을 위로 굴리면 가까워짐 (false면 반대)")]
        [SerializeField] private bool scrollUpZoomsIn = true;

        private CinemachineOrbitalFollow _orbital;
        private float _target;
        private bool _hasTarget;
        private float _lastStepTime = -10f;
        private int _lastDir;
        private float _searchTimer;
        private readonly System.Collections.Generic.HashSet<int> _seenCameras = new System.Collections.Generic.HashSet<int>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (FindAnyObjectByType<CameraWheelZoom>() != null) return;
            var go = new GameObject("[CameraWheelZoom]");
            DontDestroyOnLoad(go);
            go.AddComponent<CameraWheelZoom>();
        }

        private void Update()
        {
            if (!FindOrbital()) return;

            ref InputAxis axis = ref _orbital.RadialAxis;
            float min = Mathf.Min(axis.Range.x, axis.Range.y);
            float max = Mathf.Max(axis.Range.x, axis.Range.y);
            if (max - min < 0.0001f) return;

            if (!_hasTarget)
            {
                _target = Mathf.Clamp(axis.Value, min, max);
                // 처음 보는 카메라면 (게임 시작) 가장 멀리서 시작
                if (startFullyZoomedOut && _seenCameras.Add(_orbital.GetInstanceID()))
                {
                    _target = max; // RadialAxis 값이 클수록 멀다
                    axis.Value = max;
                }
                _hasTarget = true;
            }

            // UI가 떠서 커서가 풀려 있으면 줌하지 않는다 (UI 스크롤과 겹치지 않게)
            bool canZoom = ZoomEnabled && Cursor.lockState == CursorLockMode.Locked;
            int dir = canZoom ? ReadWheelDirection() : 0;
            if (dir != 0)
            {
                // 같은 방향이 아주 짧은 간격으로 이어지면 한 칸으로 묶는다 (고해상도 휠)
                bool sameNotch = dir == _lastDir && Time.unscaledTime - _lastStepTime < stepInterval;
                if (!sameNotch)
                {
                    float step = (max - min) / Mathf.Max(1, stepsFullRange);
                    float sign = scrollUpZoomsIn ? -dir : dir; // RadialAxis 값이 작을수록 가까움
                    _target = Mathf.Clamp(_target + sign * step, min, max);
                }
                _lastDir = dir;
                _lastStepTime = Time.unscaledTime;
            }

            float t = 1f - Mathf.Exp(-smoothSpeed * Time.unscaledDeltaTime);
            axis.Value = Mathf.Lerp(axis.Value, _target, t);
        }

        /// <summary>이번 프레임 휠 방향: 위 = 1, 아래 = -1, 없음 = 0 (마우스마다 다른 값 크기는 버린다).</summary>
        public static int ReadWheelDirection()
        {
            float y = 0f;
#if ENABLE_INPUT_SYSTEM
            if (Mouse.current != null) y = Mouse.current.scroll.ReadValue().y;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            if (Mathf.Abs(y) < 0.0001f) y = Input.mouseScrollDelta.y;
#endif
            if (y > 0.0001f) return 1;
            if (y < -0.0001f) return -1;
            return 0;
        }

        /// <summary>현재 쓰는 OrbitalFollow 카메라를 찾고, 그 카메라의 휠 입력(Orbit Scale)을 끈다.</summary>
        private bool FindOrbital()
        {
            if (_orbital != null && _orbital.isActiveAndEnabled) return true;

            _searchTimer -= Time.unscaledDeltaTime;
            if (_searchTimer > 0f) return false;
            _searchTimer = 0.5f;

            _orbital = null;
            _hasTarget = false;
            foreach (CinemachineOrbitalFollow o in FindObjectsByType<CinemachineOrbitalFollow>(FindObjectsSortMode.None))
            {
                if (!o.isActiveAndEnabled) continue;
                _orbital = o;
                break;
            }
            if (_orbital == null) return false;

            // 배틀그라운드식 구도 (캐릭터를 화면 조금 아래에, 앞/위를 더 보이게). 끄려면 CameraBattlegroundsFraming.Enabled = false
#pragma warning disable CS0162
            if (CameraBattlegroundsFraming.Enabled && _orbital.GetComponent<CameraBattlegroundsFraming>() == null)
                _orbital.gameObject.AddComponent<CameraBattlegroundsFraming>();
#pragma warning restore CS0162

            var controller = _orbital.GetComponent<CinemachineInputAxisController>();
            if (controller != null && controller.Controllers != null)
            {
                foreach (var c in controller.Controllers)
                {
                    if (c == null || string.IsNullOrEmpty(c.Name)) continue;
                    if (c.Name.Contains("Scale") || c.Name.Contains("Radial")) c.Enabled = false;
                }
            }
            return true;
        }
    }
}
