using System;
using System.Security.Cryptography;
using System.Text;
using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Client;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// TEMPORARY debug commands /0, /1, /2 and /3, for going through the boss fights and the encounters of the game (see
/// BossRoomCoop.DebugCommands), and shell shards for them (/3). To be taken out again once they are gone through. /1,
/// /2 and /3 work only once /0 came with the key after it, which only the players who test with them know (see
/// <see cref="KeyHash"/>), in this run of the game or from any player of the session (see BossRoomCoop.MayDebug).
/// </summary>
internal class DebugFightCommand : IClientCommand, ICommandWithDescription {
    /// <summary>
    /// The SHA-256 of the key that has to follow the first /0 of a run of the game, in lowercase hex. The code is
    /// public and so are the versions that carried these commands before: until then every command does nothing and
    /// says nothing, so nobody else takes the players anywhere (USER 11-09 "看起来下次/0还得带一串密钥才行"; a simpler
    /// key, USER 11-21 "密钥换个简单点的吧").
    /// </summary>
    private const string KeyHash = "57f87ef6d90c2cfacd36767db1db1735cd832aa266c9543195bf71b8e6d681da";

    /// <summary>
    /// The boss rooms, which carry out the command in every player's game.
    /// </summary>
    private readonly BossRoomCoop _bossRoomCoop;

    /// <summary>
    /// The number of the command, 0, 1 or 2.
    /// </summary>
    private readonly int _command;

    public DebugFightCommand(BossRoomCoop bossRoomCoop, int command) {
        _bossRoomCoop = bossRoomCoop;
        _command = command;
    }

    /// <inheritdoc />
    public string Trigger => $"/{_command}";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => _command switch {
        0 => "Temporary debug, with the key: turn the debug commands on for every player of the session.",
        1 => "Temporary debug, after /0 with the key: take every player to the next boss fight, or the one of a " +
             "number, which starts anew.",
        2 => "Temporary debug, after /0 with the key: take every player to the next encounter, or the one of a " +
             "number, which starts anew.",
        _ => "Temporary debug, after /0 with the key: give every player as many shell shards as they can carry, or " +
             "a number of them."
    };

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (_command == 0) {
            // The command itself comes first
            var withKey = arguments.Length >= 2 && IsTheKey(arguments[1]);
            if (!withKey && !_bossRoomCoop.MayDebug) {
                return;
            }

            _bossRoomCoop.TurnDebugOn(withKey);
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Debug: the debug commands are on for everyone in this session. Type /1 for a boss fight and /2 for " +
                "an encounter, with a number after it for that one, and /3 for shell shards, with a number for that " +
                "many.",
                "调试：调试命令已打开，这次联机里大家都能用。输入 /1 去一场 boss 战，/2 去一场遭遇战，后面加编号就去那一场；" +
                "/3 把大家的甲壳碎片加满，后面加数字就加那么多。"
            ));
            return;
        }

        if (!_bossRoomCoop.MayDebug) {
            return;
        }

        // The first of them that is used in a session turns them on in it
        _bossRoomCoop.TurnDebugOn(false);

        if (_command == 3) {
            int? amount = null;
            if (arguments.Length >= 2) {
                if (!int.TryParse(arguments[1], out var given) || given < 1) {
                    UiManager.InternalChatBox.AddMessage(Lang.Pick(
                        "Debug: the number after /3 is to be 1 or more.",
                        "调试：/3 后面的数字要大于 0。"
                    ));
                    return;
                }

                amount = given;
            }

            _bossRoomCoop.RunDebugShards(amount);
            return;
        }

        // A number after it goes to that fight of its list, from 1
        var count = BossRoomCoop.DebugFightCount(_command);
        int? number = null;
        if (arguments.Length >= 2) {
            if (!int.TryParse(arguments[1], out var given) || given < 1 || given > count) {
                UiManager.InternalChatBox.AddMessage(Lang.Pick(
                    $"Debug: the number goes from 1 to {count}.",
                    $"调试：编号要在 1 到 {count} 之间。"
                ));
                return;
            }

            number = given;
        }

        _bossRoomCoop.RunDebugTrip(_command, number);
    }

    /// <summary>
    /// Whether the given text is the key (see <see cref="KeyHash"/>).
    /// </summary>
    private static bool IsTheKey(string text) {
        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
        return string.Equals(hash, KeyHash, StringComparison.OrdinalIgnoreCase);
    }
}
