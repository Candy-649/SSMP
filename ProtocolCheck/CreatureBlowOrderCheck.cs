using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class CreatureBlowOrderCheck {
    private static readonly CreatureBlow FirstBlow = new(1, 18);
    private static readonly CreatureBlow SecondBlow = new(2, 18);
    private static readonly Step Stagger = new("stagger", 1);
    private static readonly Step NextAttack = new("next attack", 3);

    public static void Run() {
        CheckBossOrder(stepFirst: true, delayed: false);
        CheckBossOrder(stepFirst: false, delayed: false);
        CheckBossOrder(stepFirst: true, delayed: true);
        CheckBossOrder(stepFirst: false, delayed: true);
        CheckInterleavedStrikers();
        CheckAppliedHistory();
        CheckExactStepBeforeFallback();
        CheckLocalStepWindow();
        CheckForcedStepStartsNewHistory();
        CheckKeptStepDecision();
        CheckBranchEvidence();
        CheckWaitingSteps();
        CheckReplaysBeforeTheirTurn();
        CheckUnnumberedReplayIsNotRemembered();
        CheckReplayDuringDrain();
        Console.WriteLine("Creature blow order passed: both delivery orders, delayed messages, " +
                          "interleaved strikers, local-step matching, diverged branches, waiting-step groups and early replays.");
    }

    private static void CheckBranchEvidence() {
        Expect(CreatureStepOrder.HasDifferentBranch("Launch", "Miss", "Launch", "Catch"),
            "Two different exits from the same launch should count as a split.");
        Expect(!CreatureStepOrder.HasDifferentBranch("Launch", "Miss", "Recover", "Catch"),
            "A transition from a different state must not be mistaken for the same attack.");
        Expect(!CreatureStepOrder.HasDifferentBranch("Launch", "Miss", "Launch", "Miss"),
            "Both games taking the same exit is not a split.");
        Expect(!CreatureStepOrder.HasDifferentBranch(null, "Miss", null, "Catch"),
            "Missing source states do not prove a split.");
    }

    private static void CheckBossOrder(bool stepFirst, bool delayed) {
        var boss = new BossModel();
        var localStagger = Stagger with { Rolls = 2, OwnWay = true };
        if (stepFirst) {
            boss.TakeSceneStep(Stagger, FirstBlow);
            if (delayed) {
                boss.TakeSceneStep(NextAttack);
            }
            boss.ReplayHit(FirstBlow, localStagger);
        } else {
            boss.ReplayHit(FirstBlow, localStagger);
            if (delayed) {
                boss.PlayLocalStep(NextAttack);
            }
            boss.TakeSceneStep(Stagger, FirstBlow);
        }

        if (!stepFirst || !delayed) {
            boss.TakeSceneStep(NextAttack);
        }

        var scenario = $"stepFirst={stepFirst}, delayed={delayed}";
        Expect(boss.Health == 100 - BossModel.Damage, $"Expected one hit ({scenario})");
        Expect(boss.Actions.SequenceEqual(new[] { Stagger.State, NextAttack.State }),
            $"Expected one stagger followed by the next attack ({scenario})");
    }

    private static void CheckInterleavedStrikers() {
        var boss = new BossModel();
        var recoil = new Step("recoil", 4);
        boss.TakeSceneStep(Stagger, FirstBlow);
        boss.TakeSceneStep(recoil, SecondBlow);
        boss.ReplayHit(FirstBlow, Stagger);
        boss.ReplayHit(SecondBlow, recoil);

        Expect(boss.Health == 100 - 2 * BossModel.Damage, "Both attackers' blows should deal damage");
        Expect(boss.Actions.SequenceEqual(new[] { Stagger.State, recoil.State }),
            "A second attacker erased the first attacker's applied host step");
    }

    private static void CheckAppliedHistory() {
        var blows = new AppliedCreatureBlows<string>();
        blows.Record("boss", FirstBlow);
        Expect(!blows.HasAppliedThrough("boss", SecondBlow), "Equal strike numbers must not match across players");
        Expect(!blows.HasAppliedThrough("minion", FirstBlow), "One action must not suppress a different state machine");

        var older = FirstBlow with { Number = FirstBlow.Number - 1 };
        var newer = FirstBlow with { Number = FirstBlow.Number + 1 };
        blows.Record("boss", newer);
        blows.Record("boss", older);
        Expect(blows.HasAppliedThrough("boss", FirstBlow), "An older host step lowered the applied strike number");
        Expect(!blows.HasAppliedThrough("boss", newer with { Number = newer.Number + 1 }),
            "A future strike was suppressed");
        blows.Clear();
        Expect(!blows.HasAppliedThrough("boss", FirstBlow),
            "The next room retained an applied blow from the previous room");
    }

    private static void CheckExactStepBeforeFallback() {
        var steps = new[] { Stagger with { Rolls = 0, OwnWay = true }, NextAttack, Stagger };
        var index = FindLocalStep(steps, Stagger);
        Expect(index == 2, "The exact state and rolls should beat an earlier fallback");
        index = FindLocalStep(steps[..2], Stagger);
        Expect(index == 0, "A local step set off by the blow should match despite different rolls");
        Expect(FindLocalStep(new[] { Stagger with { Rolls = 0 }, NextAttack }, Stagger) == -1,
            "A regular step at a different roll count must not match");
    }

    private static void CheckLocalStepWindow() {
        var steps = new List<(Step Step, float At)> { (Stagger, 0f) };
        for (var i = 1; i <= 12; i++) {
            var at = i * 0.0025f;
            steps.Add((NextAttack with { Rolls = i + 2 }, at));
            CreatureStepOrder.PruneLocalSteps(steps, at, static entry => entry.At);
        }

        CreatureStepOrder.PruneLocalSteps(steps, 0.4f, static entry => entry.At);
        var index = CreatureStepOrder.FindLocalStep(
            steps, Stagger.State, static entry => entry.Step.State,
            static entry => entry.Step.Rolls == Stagger.Rolls, static entry => entry.Step.OwnWay
        );
        Expect(index == 0 && steps.Count == 13, "A delayed step should still match after twelve quick transitions");

        CreatureStepOrder.PruneLocalSteps(steps, 1f, static entry => entry.At);
        Expect(steps.Count == 13, "A step exactly one second old should remain eligible");
        CreatureStepOrder.PruneLocalSteps(steps, 1.01f, static entry => entry.At);
        Expect(steps.Count is > 1 and < 13 && steps[0].At > 0f, "Expired entries should be removed");
        CreatureStepOrder.PruneLocalSteps(steps, 3f, static entry => entry.At);
        Expect(steps.Count == 1 && steps[0].Step.Rolls == 14, "An idle creature should retain its most recent step");
    }

    private static void CheckForcedStepStartsNewHistory() {
        var waiting = new BossModel();
        waiting.PlayLocalStep(Stagger);
        waiting.TakeSceneStep(NextAttack, deferIfMissing: true);
        waiting.TakeSceneStep(Stagger);
        Expect(waiting.Actions.SequenceEqual(new[] { Stagger.State }),
            "A deferred host step should leave local history available for the next update");

        var forced = new BossModel();
        forced.PlayLocalStep(Stagger);
        forced.TakeSceneStep(NextAttack);
        forced.TakeSceneStep(Stagger);
        Expect(forced.Actions.SequenceEqual(new[] { Stagger.State, NextAttack.State, Stagger.State }),
            "A forced host step should invalidate the old occurrence of a state before the host returns to it");
    }

    private static void CheckKeptStepDecision() {
        Expect(CreatureStepOrder.DecideKeptStep(false, false, false, 0.99f, 1f) == KeptCreatureStep.Wait,
            "A local move can still reach the next host step before the deadline");
        Expect(CreatureStepOrder.DecideKeptStep(false, false, false, 1f, 1f) == KeptCreatureStep.CatchUp,
            "At the deadline the whole creature catches up to the latest state");

        foreach (var reason in new[] { (true, false, false), (false, true, false), (false, false, true) }) {
            var (held, interrupted, cannotReach) = reason;
            Expect(CreatureStepOrder.DecideKeptStep(held, interrupted, cannotReach, 0, 1f) == KeptCreatureStep.TakeFirst,
                "A held, interrupted or unreachable step must run before later steps");
            Expect(CreatureStepOrder.DecideKeptStep(held, interrupted, cannotReach, 2, 1f) == KeptCreatureStep.TakeFirst,
                "A timeout must not skip a step that must run first");
        }
    }

    private static void CheckWaitingSteps() {
        var queue = new CreatureBlowQueue<(string State, CreatureBlow? Blow)>(
            ("hit counted", FirstBlow), FirstBlow, 10, static step => step.Blow
        );
        queue.Add(("hit reaction", FirstBlow), 10.1f);
        queue.Add(("wait for next attack", null), 10.2f);
        queue.Add(("second hit counted", SecondBlow), 10.5f);

        Expect(queue.WaitingFor == FirstBlow, "Later steps must wait for the head blow");
        Expect(queue.WaitingFor != SecondBlow, "A different attacker's replay must not release the head");
        Expect(!queue.HasTimedOut(10.9f, 1), "The steps should wait within the existing deadline");
        var first = queue.TakeReadySteps();
        Expect(first.Select(step => step.State).SequenceEqual(
            new[] { "hit counted", "hit reaction", "wait for next attack" }),
            "One blow should release its full group without taking the following blow");

        Expect(queue.WaitingFor == SecondBlow && queue.Count == 1, "The next blow should remain queued");
        Expect(!queue.HasTimedOut(11, 1), "The next blow keeps its own arrival time");
        Expect(queue.HasTimedOut(11.5f, 1), "A missing replay must eventually allow the host step to run");
        Expect(queue.TakeReadySteps().Single().State == "second hit counted" &&
               queue.WaitingFor == null && queue.Count == 0, "Releasing an expired blow should empty its group");
    }

    private static void CheckReplaysBeforeTheirTurn() {
        var thirdBlow = FirstBlow with { Number = 19 };
        var fourthBlow = SecondBlow with { Number = 19 };
        var queue = new CreatureBlowQueue<(string State, CreatureBlow? Blow)>(
            ("first reaction", FirstBlow), FirstBlow, 10, static step => step.Blow
        );
        queue.Add(("second reaction", SecondBlow), 10.1f);
        queue.Add(("after second", null), 10.2f);
        queue.Add(("third reaction", thirdBlow), 10.5f);
        queue.Add(("fourth reaction", fourthBlow), 10.6f);

        Expect(!queue.OnReplay(fourthBlow) && !queue.OnReplay(SecondBlow),
            "Early replays must wait behind the head blow");
        Expect(!queue.OnReplay(SecondBlow), "A repeated early replay must still wait behind the head");
        Expect(queue.OnReplay(FirstBlow), "The first replay should release the head");
        Expect(queue.TakeReadySteps().Select(step => step.State).SequenceEqual(
                new[] { "first reaction", "second reaction", "after second" }),
            "A replay that arrived early was forgotten when its step reached the head");

        Expect(queue.WaitingFor == thirdBlow && !queue.HasTimedOut(11.4f, 1),
            "The missing replay must keep its own deadline and hold the steps behind it");
        Expect(queue.HasTimedOut(11.5f, 1), "The missing replay must still time out");
        Expect(queue.TakeReadySteps().Select(step => step.State).SequenceEqual(
                new[] { "third reaction", "fourth reaction" }) && queue.Count == 0,
            "After the timeout a step whose replay came early should be released as well");
    }

    private static void CheckReplayDuringDrain() {
        var queue = new CreatureBlowQueue<CreatureBlow>(FirstBlow, FirstBlow, 0, static step => step);
        queue.Add(SecondBlow, 0.1f);
        Expect(queue.OnReplay(FirstBlow) && queue.TakeReadySteps().Single() == FirstBlow, "Release the first group");
        Expect(!queue.HeadReplayed && queue.OnReplay(SecondBlow) && queue.HeadReplayed,
            "A replay triggered while applying the first group must be available to the same drain");
        Expect(queue.TakeReadySteps().Single() == SecondBlow && !queue.HeadReplayed && queue.Count == 0,
            "The newly released group is delivered exactly once");
    }

    private static void CheckUnnumberedReplayIsNotRemembered() {
        var unnumbered = SecondBlow with { Number = 0 };
        var queue = new CreatureBlowQueue<(string State, CreatureBlow? Blow)>(
            ("first reaction", FirstBlow), FirstBlow, 10, static step => step.Blow
        );
        queue.Add(("unnumbered reaction", unnumbered), 10.1f);

        Expect(!queue.OnReplay(unnumbered) && queue.OnReplay(FirstBlow),
            "An unnumbered replay must not release an earlier blow");
        Expect(queue.TakeReadySteps().Count == 1 && queue.WaitingFor == unnumbered,
            "An unnumbered replay is not proof that a later step's blow already ran");
        Expect(queue.OnReplay(unnumbered), "An unnumbered replay can still release a matching head");
    }

    private static int FindLocalStep(IReadOnlyList<Step> steps, Step remote) =>
        CreatureStepOrder.FindLocalStep(
            steps, remote.State, static step => step.State, step => step.Rolls == remote.Rolls,
            static step => step.OwnWay
        );

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }

    private readonly record struct Step(string State, int Rolls, bool OwnWay = false);

    private sealed class BossModel {
        private readonly AppliedCreatureBlows<string> _sceneBlows = new();
        private readonly List<Step> _localSteps = new();

        public const int Damage = 7;
        public int Health { get; private set; } = 100;
        public List<string> Actions { get; } = new();

        public void ReplayHit(CreatureBlow blow, Step reaction) {
            Health -= Damage;
            if (!_sceneBlows.HasAppliedThrough("control", blow)) {
                PlayLocalStep(reaction);
            }
        }

        public void PlayLocalStep(Step step) {
            _localSteps.Add(step);
            Actions.Add(step.State);
        }

        public void TakeSceneStep(Step step, CreatureBlow? blow = null, bool deferIfMissing = false) {
            var index = FindLocalStep(_localSteps, step);
            if (index >= 0) {
                _localSteps.RemoveRange(0, index + 1);
                return;
            }

            if (deferIfMissing) {
                return;
            }

            _localSteps.Clear();
            if (blow is { } cause) {
                _sceneBlows.Record("control", cause);
            }
            Actions.Add(step.State);
        }
    }
}
