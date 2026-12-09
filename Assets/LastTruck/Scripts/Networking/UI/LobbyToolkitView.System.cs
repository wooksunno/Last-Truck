using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck.Networking
{
    /// <summary>
    /// LobbyToolkitView: SystemUI의 알림/확인 팝업과 로딩 창을 메뉴 디자인으로 그린다 (ISystemUIView).
    /// 메뉴 씬에 있는 동안 SystemUI에 등록되고, 큐/콜백 관리는 그대로 SystemUI가 한다.
    /// 게임 씬에서는 이 화면이 없으므로 SystemUI가 예전 패널을 쓴다.
    /// </summary>
    public partial class LobbyToolkitView : ISystemUIView
    {
        #region 상태

        private VisualElement _sysPopupDim, _sysPopupHeader, _sysPopupButtons;
        private Label _sysPopupMessage;
        private Action _sysConfirm, _sysCancel;
        private bool _sysTwoButtons;

        private VisualElement _sysLoadingDim, _sysSpinner, _sysLoadingButtons;
        private Label _sysLoadingMessage;
        private Action _sysLoadingCancel;
        private float _sysSpinAngle;

        #endregion

        #region 만들기 / 등록

        private void BuildSystemWindows()
        {
            // 로딩: 화면 전체를 어둡게 덮고 가운데 작은 판 (돌아가는 원 + 문구 + [취소])
            _sysLoadingDim = Modal(out VisualElement lw, "mn-modal mn-sys-loading");
            var row = Row("mn-sys-loading-row");
            _sysSpinner = Box("mn-spinner");
            _sysSpinner.pickingMode = PickingMode.Ignore;
            row.Add(_sysSpinner);
            _sysLoadingMessage = L(string.Empty, "mn-sys-msg mn-sys-loading-msg");
            row.Add(_sysLoadingMessage);
            lw.Add(row);
            _sysLoadingButtons = Box("mn-modal-buttons");
            _sysLoadingButtons.Add(Btn("취소", () => _sysLoadingCancel?.Invoke(), "red"));
            lw.Add(_sysLoadingButtons);

            // 알림 / 확인 (팝업은 항상 로딩 창보다 위)
            _sysPopupDim = Modal(out VisualElement pw, "mn-modal");
            _sysPopupHeader = Box(null);
            pw.Add(_sysPopupHeader);
            pw.Add(Tape());
            _sysPopupMessage = L(string.Empty, "mn-sys-msg");
            pw.Add(_sysPopupMessage);
            _sysPopupButtons = Box("mn-modal-buttons");
            _sysPopupButtons.AddToClassList("mn-sys-buttons");
            pw.Add(_sysPopupButtons);
        }

        private void RegisterSystemView() => SystemUI.SetView(this);

        private void UnregisterSystemView() => SystemUI.ClearView(this);

        #endregion

        #region ISystemUIView

        void ISystemUIView.ShowPopup(string title, string message, string confirmLabel, string cancelLabel, Action onConfirm, Action onCancel)
        {
            if (_sysPopupDim == null) return;
            _sysConfirm = onConfirm;
            _sysCancel = onCancel;
            _sysTwoButtons = cancelLabel != null;

            _sysPopupHeader.Clear();
            _sysPopupHeader.Add(Header(string.IsNullOrEmpty(title) ? "알림" : title, _sysTwoButtons ? "CONFIRM" : "NOTICE"));
            _sysPopupMessage.text = message ?? string.Empty;

            _sysPopupButtons.Clear();
            if (_sysTwoButtons) _sysPopupButtons.Add(Btn(cancelLabel, () => _sysCancel?.Invoke()));
            _sysPopupButtons.Add(Btn(string.IsNullOrEmpty(confirmLabel) ? "확인" : confirmLabel, () => _sysConfirm?.Invoke(), "primary"));

            Show(_sysPopupDim, true);
            _sysPopupDim.BringToFront();
        }

        void ISystemUIView.HidePopup()
        {
            _sysConfirm = null;
            _sysCancel = null;
            Show(_sysPopupDim, false);
        }

        void ISystemUIView.ShowLoading(string message, Action onCancel)
        {
            if (_sysLoadingDim == null) return;
            _sysLoadingCancel = onCancel;
            _sysLoadingMessage.text = message ?? string.Empty;
            Show(_sysLoadingButtons, onCancel != null);
            bool wasShown = IsShown(_sysLoadingDim);
            Show(_sysLoadingDim, true);
            if (!wasShown)
            {
                _sysLoadingDim.BringToFront();
                if (IsShown(_sysPopupDim)) _sysPopupDim.BringToFront();   // 팝업은 로딩 위
            }
        }

        void ISystemUIView.HideLoading()
        {
            _sysLoadingCancel = null;
            Show(_sysLoadingDim, false);
        }

        #endregion

        #region 매 프레임 (돌아가는 원, Enter/Esc)

        private bool IsSystemPopupOpen => IsShown(_sysPopupDim);

        private void UpdateSystemWindows()
        {
            if (IsShown(_sysLoadingDim) && _sysSpinner != null)
            {
                _sysSpinAngle = (_sysSpinAngle + 360f * Time.unscaledDeltaTime) % 360f;
                _sysSpinner.style.rotate = new Rotate(new Angle(_sysSpinAngle, AngleUnit.Degree));
            }

            if (!IsSystemPopupOpen) return;
            // Enter = 확인, Esc = 아니오(확인 창) / 닫기(알림)
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                _sysConfirm?.Invoke();
            else if (Input.GetKeyDown(KeyCode.Escape))
                (_sysTwoButtons ? _sysCancel : _sysConfirm)?.Invoke();
        }

        #endregion
    }
}
