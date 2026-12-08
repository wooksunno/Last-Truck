using Unity.Cinemachine;
using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 배틀그라운드식 화면 구도: 캐릭터를 화면 정중앙 대신 조금 아래(+살짝 왼쪽)에 두고,
    /// 그만큼 플레이어 앞쪽/위쪽을 더 보여 준다.
    ///
    /// 카메라 위치(궤도, 거리, 줌)는 그대로 두고 "바라보는 방향"만 위로 pitchUp도, 오른쪽으로 shoulderYaw도 돌린다.
    /// 각도로 돌리기 때문에 휠로 줌 인/아웃해도 캐릭터가 화면에서 같은 자리에 있다.
    /// 씬은 수정하지 않는다: CameraWheelZoom이 게임 시작 때 궤도 카메라(CinemachineOrbitalFollow)에 자동으로 붙인다.
    ///
    /// ── 예전 구도로 되돌리기 ──
    ///  아래 Enabled를 false로 바꾸면 이 스크립트가 붙지 않아 예전과 똑같아진다.
    ///  (예전 구도 = 씬의 카메라 설정 그대로: Hard Look At, LookAtOffset (0,0,0) → 캐릭터 화면 정중앙,
    ///   Orbital Follow TargetOffset (0, 1.3, 0), 세로 각도 기본 17.5°, FOV 56.7. 이 값들은 씬에 그대로 남아 있다.)
    /// </summary>
    [AddComponentMenu("Cinemachine/Extensions/Camera Battlegrounds Framing")]
    public class CameraBattlegroundsFraming : CinemachineExtension
    {
        /// <summary>false = 예전 구도(캐릭터 화면 정중앙). 되돌리고 싶으면 false로.</summary>
        public const bool Enabled = true;

        [Tooltip("시선을 위로 드는 각도 (도). 클수록 캐릭터가 화면 아래로 가고 앞/위가 더 보인다.")]
        [SerializeField] private float pitchUp = 9f;
        [Tooltip("시선을 오른쪽으로 돌리는 각도 (도). 클수록 캐릭터가 화면 왼쪽으로 간다 (어깨 너머 느낌). 0이면 가운데.")]
        [SerializeField] private float shoulderYaw = 3f;

        protected override void PostPipelineStageCallback(
            CinemachineVirtualCameraBase vcam, CinemachineCore.Stage stage,
            ref CameraState state, float deltaTime)
        {
            if (stage != CinemachineCore.Stage.Aim) return;
            if (Mathf.Approximately(pitchUp, 0f) && Mathf.Approximately(shoulderYaw, 0f)) return;

            Quaternion q = state.GetCorrectedOrientation();
            // 화면 기준: 위로 pitchUp, 오른쪽으로 shoulderYaw (세상 위쪽 축 기준으로 돌려서 화면이 기울지 않게)
            Quaternion turned = Quaternion.AngleAxis(shoulderYaw, Vector3.up) * q;
            Quaternion lifted = Quaternion.AngleAxis(-pitchUp, turned * Vector3.right) * turned;
            state.OrientationCorrection = state.OrientationCorrection * (Quaternion.Inverse(q) * lifted);
        }
    }
}
