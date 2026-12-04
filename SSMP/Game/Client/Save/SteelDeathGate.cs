using System;
using System.Collections;

namespace SSMP.Game.Client.Save;

internal sealed class SteelDeathGate(IEnumerator death) {
    private IEnumerator? _death = death;
    private bool _done;

    internal IEnumerator Wait() {
        while (!_done) yield return null;
    }

    internal IEnumerator? Confirm() {
        var pending = _death;
        if (pending == null) return null;
        _death = null;
        return Run(pending);
    }

    private IEnumerator Run(IEnumerator pending) {
        try {
            while (pending.MoveNext()) yield return pending.Current;
        } finally {
            (pending as IDisposable)?.Dispose();
            _done = true;
        }
    }

    internal void Cancel() {
        (_death as IDisposable)?.Dispose();
        _death = null;
        _done = true;
    }
}
