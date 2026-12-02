using System;
using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.Client;

internal sealed class ArenaWaveProgress<TCreature, TMachine>(Func<TCreature, bool> isAlive)
    where TMachine : notnull {
    private readonly HashSet<TCreature> _creatures = [];
    private readonly Dictionary<TMachine, int> _machineWaves = new();

    public void AddCreature(TCreature creature) => _creatures.Add(creature);

    public void AddMachine(TMachine machine, int wave) => _machineWaves[machine] = wave;

    public bool DeathAlreadyCounted(int waveAtDeath, int startedWave, int enemies) =>
        waveAtDeath < startedWave && _creatures.Count(isAlive) >= enemies;

    public bool IsStaleWaveEnd(TMachine machine, int currentWave) =>
        _machineWaves.TryGetValue(machine, out var wave) && wave < currentWave && _creatures.Any(isAlive);
}
