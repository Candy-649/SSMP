using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// Components that one part of the mod keeps from being seen or heard, rather than switching them off: the rest of the
/// mod switches the parts of the other players' characters on and off as they play, and the game does the same to its
/// own, so this only adds to what they decide and takes nothing away from it when it ends. What is to be kept off is
/// gathered anew each frame, and what is no longer gathered is let go. A component that something else keeps off
/// already is left to it.
/// </summary>
internal abstract class KeptOff<T> where T : Component {
    /// <summary>
    /// The components that are kept off, which are let go once they are no longer gathered.
    /// </summary>
    private readonly HashSet<T> _keptOff = [];

    /// <summary>
    /// The components gathered to be kept off this frame.
    /// </summary>
    private readonly HashSet<T> _keepOff = [];

    /// <summary>
    /// The components of one object, kept to be filled again.
    /// </summary>
    private readonly List<T> _found = [];

    /// <summary>
    /// The components that are let go this frame, kept to be filled again.
    /// </summary>
    private readonly List<T> _letGo = [];

    /// <summary>
    /// Whether anything is kept off.
    /// </summary>
    public bool Any => _keptOff.Count > 0;

    /// <summary>
    /// Whether a component is kept off, by this or by anything else.
    /// </summary>
    protected abstract bool IsOff(T component);

    /// <summary>
    /// Keeps a component off, or lets it go.
    /// </summary>
    protected abstract void Set(T component, bool off);

    /// <summary>
    /// Starts gathering what is to be kept off this frame.
    /// </summary>
    public void Gather() {
        _keepOff.Clear();
    }

    /// <summary>
    /// Gathers the components of an object to be kept off this frame, and those of everything under it if asked to.
    /// </summary>
    public void KeepOff(GameObject gameObject, bool withChildren) {
        if (withChildren) {
            gameObject.GetComponentsInChildren(true, _found);
        } else {
            gameObject.GetComponents(_found);
        }

        foreach (var component in _found) {
            _keepOff.Add(component);
        }
    }

    /// <summary>
    /// Keeps off what was gathered, and lets go what was kept off and is no longer gathered.
    /// </summary>
    public void Apply() {
        foreach (var component in _keepOff) {
            if (component != null && !IsOff(component)) {
                Set(component, true);
                _keptOff.Add(component);
            }
        }

        _letGo.Clear();
        foreach (var component in _keptOff) {
            if (!_keepOff.Contains(component)) {
                _letGo.Add(component);
            }
        }

        foreach (var component in _letGo) {
            _keptOff.Remove(component);
            if (component != null) {
                Set(component, false);
            }
        }
    }

    /// <summary>
    /// Lets go everything that was kept off.
    /// </summary>
    public void LetGoOfAll() {
        _keepOff.Clear();
        Apply();
    }
}

/// <summary>
/// Renderers that one part of the mod keeps from drawing.
/// </summary>
internal sealed class KeptFromDrawing : KeptOff<Renderer> {
    /// <inheritdoc/>
    protected override bool IsOff(Renderer component) => component.forceRenderingOff;

    /// <inheritdoc/>
    protected override void Set(Renderer component, bool off) => component.forceRenderingOff = off;
}

/// <summary>
/// Audio sources that one part of the mod keeps from being heard, while what they play goes on.
/// </summary>
internal sealed class KeptSilent : KeptOff<AudioSource> {
    /// <inheritdoc/>
    protected override bool IsOff(AudioSource component) => component.mute;

    /// <inheritdoc/>
    protected override void Set(AudioSource component, bool off) => component.mute = off;
}
