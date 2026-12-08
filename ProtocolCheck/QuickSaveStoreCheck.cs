using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class QuickSaveStoreCheck {
    internal static void Run() {
        UnifiedSlotDocumentCheck.Run();
        var directory = Directory.CreateTempSubdirectory("ssmp-quick-");
        try {
            var store = new QuickSaveStore(directory.FullName, 1);
            var otherSlot = new QuickSaveStore(directory.FullName, 2);
            var now = DateTime.UtcNow;
            if (store.Describe(false) != null) {
                throw new Exception("Empty quick slot has a description");
            }
            for (byte attempt = 1; attempt <= 3; attempt++) {
                store.Write(new QuickSaveRecord("Deep_Docks", now, new() {
                    ["host"] = [attempt, 15],
                    ["guest"] = [attempt, 30]
                }));
                if (store.Describe(false) != ("Deep_Docks", now)) {
                    throw new Exception("Quick slot metadata differs from capture");
                }
                CheckPlayers(store.Read(false), attempt);
                if (attempt > 1) {
                    CheckPlayers(store.Read(true), (byte) (attempt - 1));
                }
            }
            try {
                store.Write(new QuickSaveRecord("Deep_Docks", now, new() { ["guest"] = [] }));
                throw new Exception("Incomplete member was published");
            } catch (InvalidDataException) { }
            CheckPlayers(store.Read(false), 3);
            CheckPlayers(store.Read(true), 2);
            if (otherSlot.Exists(false)) {
                throw new Exception("Quick saves leaked between profiles");
            }
            var current = directory.GetFiles("*.quick", SearchOption.AllDirectories).Single();
            var bytes = File.ReadAllBytes(current.FullName);
            bytes[^1] ^= 0x1;
            File.WriteAllBytes(current.FullName, bytes);
            try {
                store.Read(false);
                throw new Exception("Damaged quick save was accepted");
            } catch (InvalidDataException) { }
            CheckPlayers(store.Read(true), 2);
            Console.WriteLine("Quick-save store passed: per-player state, slot isolation, rotation, failed writes and checksum.");
        } finally {
            directory.Delete(true);
        }
    }

    private static void CheckPlayers(QuickSaveRecord save, byte attempt) {
        if (save.Players.Count != 2 || !save.Players["host"].SequenceEqual(new byte[] { attempt, 15 }) ||
            !save.Players["guest"].SequenceEqual(new byte[] { attempt, 30 })) {
            throw new Exception("Players did not recover their own state from the selected attempt");
        }
    }
}
