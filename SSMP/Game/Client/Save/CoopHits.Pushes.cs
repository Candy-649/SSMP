using System;
using System.IO;
using MonoMod.Cil;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The things that float on the water and that a player pushes along as they swim into them or strike them
/// (SwimBumpResponse): the plants of the kelp caves that let out bubbles to bounce off. The game has each go by its own
/// player alone, so each push of a player took a plant 1.5 to 3.3 from where it was in the other games, and the
/// bubbles that it let out next with it, until it had drifted back, which takes half a minute and more. The game of the
/// player who pushes tells the others of each push, and theirs is put where it was there and pushed as hard, and goes
/// on from there by itself, as the game has it.
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Registers the hooks on where a player pushes a thing that floats: as they come into it, and while in it.
    /// </summary>
    private void RegisterPushHooks() {
        _hooks.Change(typeof(SwimBumpResponse).GetMethod("OnTriggerEnter2D", InstanceFlags), PushThroughTold);
        _hooks.Change(typeof(SwimBumpResponse).GetMethod("FixedUpdate", InstanceFlags), PushThroughTold);
    }

    /// <summary>
    /// IL hook that has the push of a player on a thing that floats go through <see cref="PushFloating"/>.
    /// </summary>
    private void PushThroughTold(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.GotoNext(
                MoveType.Before, i => i.MatchCallvirt(typeof(Rigidbody2D), nameof(Rigidbody2D.AddForce))
            );
            c.Remove();
            c.EmitDelegate<Action<Rigidbody2D, Vector2, ForceMode2D>>(PushFloating);
        } catch (Exception e) {
            Logger.Error($"Could not change how a player pushes a thing that floats:\n{e}");
        }
    }

    /// <summary>
    /// Pushes a thing that floats, as the local player does, and tells the others in the room of it.
    /// </summary>
    private void PushFloating(Rigidbody2D floating, Vector2 push, ForceMode2D mode) {
        if (TryGetPlace(floating.gameObject, out var scene, out var path)) {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) {
                writer.Write(floating.position.x);
                writer.Write(push.x);
            }

            if (SendToRoomMembers(new CoopHitUpdate {
                    Kind = CoopHitKind.Push, Scene = scene, Path = path, Hit = stream.ToArray()
                })) {
                NoteTraffic(scene, path, $"sent a push of {push.x:F1} at {floating.position.x:F1}");
            }
        }

        floating.AddForce(push, mode);
    }

    /// <summary>
    /// Pushes a thing that floats as another player pushed it in their game, from where it was there (see
    /// <see cref="PushFloating"/>).
    /// </summary>
    private static void PushAsTold(CoopHitUpdate update) {
        if (FindPlace(update) is not { } found) {
            NotReplayed(update, "push", "the thing is not here");
            return;
        }

        using var reader = new BinaryReader(new MemoryStream(update.Hit));
        var across = reader.ReadSingle();
        var push = reader.ReadSingle();
        var floating = found.GetComponent<Rigidbody2D>();
        NoteTraffic(
            update.Scene, update.Path, $"pushed by {push:F1} at {across:F1} as told, from {floating.position.x:F1}"
        );
        floating.position = new Vector2(across, floating.position.y);
        floating.AddForce(new Vector2(push, 0f), ForceMode2D.Impulse);
    }
}
