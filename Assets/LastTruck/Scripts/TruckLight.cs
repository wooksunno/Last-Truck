using UnityEngine;

namespace LastTruck
{
    public class TruckLight : MonoBehaviour
    {
        [Header("Spot Light")]
        [SerializeField] private Light frontLightL;
        [SerializeField] private Light frontLightR;

        [Header("설정")]
        [Tooltip("(지금은 쓰지 않음) 내려도 전조등은 켜진 채로 둔다.")]
        [SerializeField] private bool autoTurnOffOnExit = false;

        [Tooltip("씬에 넣어 둔 라이트 밝기에 곱하는 값 (1 = 원래 밝기, 0.667 = 3분의 2).")]
        [Range(0f, 2f)]
        [SerializeField] private float brightnessMultiplier = 2f / 3f;

        private bool isLightOn = false;
        private bool isDriving = false;

        public bool IsLightOn => isLightOn;

        private void Awake()
        {
            // 밝기만 조절 (위치/색/범위/각도는 씬 값 그대로)
            if (frontLightL != null) frontLightL.intensity *= brightnessMultiplier;
            if (frontLightR != null && frontLightR != frontLightL) frontLightR.intensity *= brightnessMultiplier;
        }

        private void Start()
        {
            // 게임 시작 시 라이트 OFF 초기화
            ApplyLightState(false);
        }

        private void Update()
        {
            // 운전 중일 때만 L 키로 전조등 토글
            if (isDriving && KeyBindings.Down(GameAction.TruckLight))
            {
                ToggleLights();
            }
        }

        public void ToggleLights()
        {
            isLightOn = !isLightOn;
            ApplyLightState(isLightOn);
        }

        public void SetLightState(bool state)
        {
            isLightOn = state;
            ApplyLightState(isLightOn);
        }

        /// <summary>
        /// TruckInteractable에서 운전 시작/종료 시 호출. 내려도 전조등은 켜진 채로 둔다.
        /// </summary>
        public void SetDrivingState(bool driving)
        {
            isDriving = driving;
        }

        private void ApplyLightState(bool state)
        {
            if (frontLightL != null) frontLightL.enabled = state;
            if (frontLightR != null) frontLightR.enabled = state;
        }
    }
}
