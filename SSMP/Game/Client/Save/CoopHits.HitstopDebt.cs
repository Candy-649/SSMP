using System;
using GlobalEnums;
using UnityEngine;
using UnityEngine.SceneManagement;
using Diag = SSMP.Logging.Diag;

namespace SSMP.Game.Client.Save;

internal partial class CoopHits {
    private const float PrivateFreezeMargin = 0.1f;

    private readonly HitstopDebt _hitstopDebt = new();
    private bool _privateNextFreezeMoment;
    private bool _repayingHitstop;
    private int _hitstopDebtScene;
    private float _hitstopDebtSince;
    private float _hitstopDebtPeak;

    private bool KeepsClashLocal => _localClashHitstop() && HasMembers;

    private void PlayClashLocally(
        Action<global::GameManager, FreezeMomentTypes, Action?> orig,
        global::GameManager self,
        FreezeMomentTypes type,
        Action? onFinish
    ) {
        _halveNextFreezeMoment = true;
        _privateNextFreezeMoment = GetRoomMembers().Count > 0;
        try {
            orig(self, type, onFinish);
        } finally {
            _halveNextFreezeMoment = false;
            _privateNextFreezeMoment = false;
        }
    }

    private void HoldPrivateFreeze(float duration) {
        if (_hitstopDebt.Idle) {
            _hitstopDebtSince = Time.unscaledTime;
            _hitstopDebtPeak = 0f;
        }

        _hitstopDebtScene = SceneManager.GetActiveScene().handle;
        _hitstopDebt.Hold(Time.unscaledTime, duration + PrivateFreezeMargin);
    }

    private void UpdateHitstopDebt() {
        if (_hitstopDebt.Idle && !_repayingHitstop) {
            return;
        }

        if (!KeepsClashLocal || SceneManager.GetActiveScene().handle != _hitstopDebtScene) {
            if (!_hitstopDebt.Idle) {
                Diag.Log($"hitstop debt dropped: {_hitstopDebt.Owed:F3}s still owed");
            }

            ClearHitstopDebt();
            return;
        }

        var real = Mathf.Min(Time.unscaledDeltaTime, Time.maximumDeltaTime);
        var repay = _hitstopDebt.Advance(Time.unscaledTime, real, Time.deltaTime);
        _hitstopDebtPeak = Mathf.Max(_hitstopDebtPeak, _hitstopDebt.Owed);
        if (repay) {
            if (Mathf.Approximately(Time.timeScale, 1f)) {
                Time.timeScale = HitstopDebt.RepayScale;
                _repayingHitstop = true;
            }

            return;
        }

        StopRepayingHitstop();
        if (_hitstopDebt.Idle) {
            Diag.Log(
                $"hitstop debt repaid: up to {_hitstopDebtPeak:F3}s owed, clear after " +
                $"{Time.unscaledTime - _hitstopDebtSince:F2}s"
            );
        }
    }

    private void ClearHitstopDebt() {
        _hitstopDebt.Clear();
        StopRepayingHitstop();
    }

    private void StopRepayingHitstop() {
        if (!_repayingHitstop) {
            return;
        }

        _repayingHitstop = false;
        if (Mathf.Approximately(Time.timeScale, HitstopDebt.RepayScale)) {
            Time.timeScale = 1f;
        }
    }
}
