using SSMP.Game.Client.Save;
using UnityEngine;

namespace UnityEngine {
    internal sealed class Renderer {
        public bool enabled = true;
        public bool forceRenderingOff;
    }
}

namespace ProtocolCheck {
    internal static class CreatureFirstDisplayCheck {
        internal static void Run() {
            var looks = new CreatureEntryLooks();
            var fly = new GameObject();
            var crawler = new GameObject();
            var flyRenderer = new Renderer();
            var crawlerRenderer = new Renderer();

            looks.Hold(fly, flyRenderer, 1f);
            looks.Hold(crawler, crawlerRenderer, 1f);
            looks.Expire(1.137f);
            Expect(flyRenderer.forceRenderingOff && flyRenderer.enabled, "an awaiting creature stays out of view");

            looks.SnapshotApplied(fly, shown: true);
            Expect(!flyRenderer.forceRenderingOff && flyRenderer.enabled, "the positioned creature can be shown");
            Expect(crawlerRenderer.forceRenderingOff, "one creature's snapshot does not reveal another");
            looks.SnapshotApplied(crawler, shown: false);
            Expect(!crawlerRenderer.forceRenderingOff && !crawlerRenderer.enabled, "the host's hidden state is kept");

            looks.Hold(fly, flyRenderer, 2f);
            looks.Hold(fly, flyRenderer, 2.5f);
            looks.Expire(2.75f);
            Expect(!flyRenderer.forceRenderingOff && flyRenderer.enabled, "a missing snapshot falls back on time");
            looks.SnapshotApplied(fly, shown: false);
            Expect(flyRenderer.enabled, "the intro no longer owns the renderer after timing out");

            looks.Hold(crawler, crawlerRenderer, 3f);
            crawlerRenderer.enabled = true;
            looks.Release(crawler);
            Expect(!crawlerRenderer.forceRenderingOff && crawlerRenderer.enabled, "release preserves native rendering changes");

            crawlerRenderer.forceRenderingOff = true;
            looks.Hold(crawler, crawlerRenderer, 4f);
            looks.Hold(fly, flyRenderer, 4f);
            looks.Clear();
            Expect(crawlerRenderer.forceRenderingOff && !flyRenderer.forceRenderingOff,
                "leaving the visit only restores renderers the intro hid");
            Console.WriteLine("Creature first display passed: per-creature snapshots, hidden state, timing, native state and cleanup.");
        }

        private static void Expect(bool condition, string scenario) {
            if (!condition) throw new InvalidOperationException($"Creature first display: {scenario}");
        }
    }
}
