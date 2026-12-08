using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;

namespace UnityEngine {
    internal static class Time {
        internal static float realtimeSinceStartup { get; set; }
    }

    internal static class Application {
        internal static string persistentDataPath { get; set; } = "";
    }
}

namespace GlobalEnums {
    internal enum MapZone { NONE, DOCKS }
}
namespace TeamCherry.Localization {
    internal static class Language {
        internal static int Selected;
        internal static int CurrentLanguage() => Selected;
    }
}
internal sealed class GameMap {
    private GlobalEnums.MapZone GetMapZoneFromSceneName(string scene) =>
        scene == "BossGate" ? GlobalEnums.MapZone.DOCKS : GlobalEnums.MapZone.NONE;
}

internal sealed class GameManager {
    internal static GameManager UnsafeInstance => instance;
    internal readonly GameMap gameMap = new();
    internal string sceneName => "DifferentScene";
    internal GlobalEnums.MapZone GetCurrentMapZoneEnum() => GlobalEnums.MapZone.NONE;
    internal static string GetFormattedMapZoneStringV2(GlobalEnums.MapZone zone) =>
        TeamCherry.Localization.Language.Selected == 0 ? "Deep Docks" : "深坞";
    internal static GameManager instance { get; } = new();
    internal int profileID { get; } = 1;
}

namespace SSMP.Logging {
    internal static class Logger {
        internal static void Warn(string message) { }
    }
}

namespace SSMP.Util {
    internal static class Lang {
        internal static string Pick(string en, string zh) => en;
    }

    internal static class SceneUtil {
        internal static string GetCurrentSceneName() => "BossGate";
    }
}

namespace SSMP.Networking.Packet.Data {
    internal enum CoopSaveUpdateKind { QuickSession }
    internal static class CoopTargets {
        internal const ushort Everyone = ushort.MaxValue;
    }

    internal sealed class CoopSaveUpdate {
        internal CoopSaveUpdateKind Kind;
        internal ulong Key, Sequence;
        internal ushort Part, TargetId;
        internal string Scene = "", ObjectPath = "", StateName = "";
        internal List<string> Names = new();
        internal List<int> Amounts = new();
        internal byte[] Bytes = [];
    }
}

namespace SSMP.Game.Client {
    internal sealed record ClientPlayerData(ushort Id, string SaveKey, string Room, string Username);
}

namespace SSMP.Game.Client.Save {
    internal partial class CoopSave(ushort id) {
        private const float HostSaveSendInterval = 0.05f;
        private const int HostSavePartsPerSend = 8;
        private readonly Dictionary<ushort, ClientPlayerData> _playerData = new();
        private readonly HashSet<ushort> _checkedMembers = new();
        private readonly FakeNet _netClient = new();
        private Func<bool>? IsHosting => () => id == 0;
        private string LocalKey => "member-" + id;
        private string? _prepared;
        internal string State { get; set; } = "";
        internal int Captures { get; private set; }
        internal bool RejectPreparation { get; set; }
        internal bool RejectCommit { get; set; }
        internal bool Frozen { get; private set; }
        internal ulong Epoch => _netClient.Epoch;
        internal bool Connected => _netClient.IsConnected;
        internal void BeginConnectionAttempt() => _netClient.ConnectionStatus = ClientConnectionStatus.Connecting;
        internal Func<bool> SteelProtectionEnabled { get; set; } = () => false;
        internal bool SteelRuntimeSlotActive { get; set; } = true;
        internal bool HasLocalSteelDeath { get; private set; }
        internal int VanillaDeaths { get; private set; }
        internal bool SteelHeld { get; private set; }

        internal void ReceiveFatalHit() {
            if (HasLocalSteelDeath) return;
            if (!CanInterceptSteelDeath) {
                VanillaDeaths++;
                return;
            }
            HasLocalSteelDeath = true;
            HoldSteelRuntime();
            ReportLocalSteelDeath();
        }

        private void HoldSteelRuntime() => SteelHeld = true;

        private void FinishSteelRuntime(bool acceptDeath) {
            if (HasLocalSteelDeath && acceptDeath) VanillaDeaths++;
            HasLocalSteelDeath = false;
            SteelHeld = false;
        }

        internal readonly Queue<CoopSaveUpdate> Sent = new();
        internal readonly ClientPlayerData Self = new(id, "member-" + id, "BossGate", "player" + id);

        internal void Connect(CoopSave other, bool loaded = true) {
            _netClient.IsConnected = true;
            _playerData[other.Self.Id] = loaded ? other.Self : other.Self with { Room = "" };
            if (loaded) _checkedMembers.Add(other.Self.Id);
            DisconnectQuickSession = () => _netClient.IsConnected = false;
        }
        internal void LosePeer(CoopSave peer) {
            _playerData.Remove(peer.Self.Id);
            _checkedMembers.Remove(peer.Self.Id);
            QuickPlayerLeft(peer.Self.Id);
        }

        internal void LoseConnection() {
            _netClient.IsConnected = false;
            Sent.Clear();
            ResetQuickConnection();
            _playerData.Clear();
            _checkedMembers.Clear();
        }

        internal void Receive(CoopSave other, CoopSaveUpdate packet) => ReceiveQuick(other.Self, packet);
        internal void Tick() => UpdateQuickSession();
        private void Send(CoopSaveUpdate update) => Sent.Enqueue(update);
        private QuickSaveRecord? _slotRecord;
        internal bool RejectSlotWrite { get; set; }
        internal bool DelaySlotWrite { get; set; }
        internal Action? CompleteSlotWrite { get; private set; }
        internal long Generation { get; private set; }
        private (long, long) GetUnifiedStamp(int slot) => (_slotRecord?.SavedUtc.Ticks ?? 0, 0);
        private QuickSaveRecord? PrepareUnifiedLoad(int slot, IReadOnlyCollection<string> keys) =>
            _slotRecord != null && keys.ToHashSet().SetEquals(_slotRecord.Players.Keys) ? _slotRecord : null;
        private QuickSaveLocation? DescribeUnifiedLoad(int slot, IEnumerable<string> keys) =>
            PrepareUnifiedLoad(slot, keys.ToArray()) is { } r ? new QuickSaveLocation(r.Scene, r.SavedUtc) : null;
        private void RememberUnifiedGeneration(int slot, long ticks) => Generation = ticks;
        private void CommitUnifiedSave(int slot, QuickSaveRecord record, Action<bool> done) {
            void Write() {
                CompleteSlotWrite = null;
                if (!RejectSlotWrite) _slotRecord = record;
                done(!RejectSlotWrite);
            }
            if (DelaySlotWrite) CompleteSlotWrite = Write;
            else Write();
        }
        private void InvalidateUnifiedSlot(int slot, Action<bool> done) {
            if (!RejectSlotWrite) _slotRecord = null;
            done(!RejectSlotWrite);
        }
        private void FreezeQuickMember(string scene) => Frozen = true;
        private string CaptureQuickMember(string scene) {
            if (!Frozen) throw new InvalidOperationException("captured before freezing");
            Captures++;
            return State;
        }
        private void PrepareQuickRestore(string json, string scene) {
            if (RejectPreparation) {
                throw new InvalidOperationException("busy player");
            }
            Frozen = true;
            _prepared = json;
        }
        private void CommitQuickRestore(Action<bool> done) {
            if (!RejectCommit) {
                State = _prepared ?? throw new InvalidOperationException("applied before preparation");
            }
            done(!RejectCommit);
        }
        private void ReleaseQuickRuntime() { Frozen = false; _prepared = null; }

        private sealed class FakeNet {
            internal ClientConnectionStatus ConnectionStatus = ClientConnectionStatus.Connected;
            internal bool IsConnected {
                get => ConnectionStatus == ClientConnectionStatus.Connected;
                set => ConnectionStatus = value ? ClientConnectionStatus.Connected : ClientConnectionStatus.NotConnected;
            }
            internal ulong Epoch { get; private set; }
            internal readonly FakeUpdates UpdateManager = new();
            internal void BeginQuickEpoch(ulong epoch, IEnumerable<ushort> participants) => Epoch = epoch;
        }

        private sealed class FakeUpdates {
            internal void SetSceneResyncRequest() { }
        }
    }
}
